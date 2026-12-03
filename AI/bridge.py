
import json
import sys
import time
from collections import defaultdict, deque
from contextlib import AsyncExitStack, asynccontextmanager
from pathlib import Path

import ollama
import uvicorn
from fastapi import FastAPI, HTTPException, Request

from briefing import (MODEL, NUM_PREDICT, PROMPT_VERSION, SYSTEM_PROMPT,  # noqa: F401
                      build_briefing, build_messages, build_schema)

USE_MCP = True
MAX_TOOL_ROUNDS = 1      # model calls before the final answer; 1 keeps latency low
TOOL_NUM_PREDICT = 120   # output cap for the tool-calling step
HERE = Path(__file__).resolve().parent

MCP_INSTRUCTIONS = """

TOOLS
You cannot see the game directly. Look at your situation with the tools before deciding:
get_npc_state, get_legal_actions, get_firing_options, get_cover_options.
Every tool takes your npc_id. Call all the tools you need at once."""

snapshots = {}       # latest state per npc_id
history = defaultdict(lambda: deque(maxlen=4))   # last few choices per npc_id
mcp_session = None
ollama_tools = []
tool_names = set()
client = ollama.AsyncClient()


# ---------------------------------------------------------------------------
# MCP connection (started once, together with the server)
# ---------------------------------------------------------------------------
@asynccontextmanager
async def lifespan(app):
    global mcp_session, ollama_tools, tool_names
    async with AsyncExitStack() as stack:
        if USE_MCP:
            from mcp import ClientSession, StdioServerParameters
            from mcp.client.stdio import stdio_client

            params = StdioServerParameters(command=sys.executable,
                                           args=[str(HERE / "mcp_server.py")],
                                           cwd=str(HERE))
            read, write = await stack.enter_async_context(stdio_client(params))
            mcp_session = await stack.enter_async_context(ClientSession(read, write))
            await mcp_session.initialize()

            tools = (await mcp_session.list_tools()).tools
            tool_names = {t.name for t in tools}
            ollama_tools = [{
                "type": "function",
                "function": {"name": t.name, "description": t.description or "",
                             # mcp 2.x calls it input_schema, mcp 1.x inputSchema
                             "parameters": getattr(t, "input_schema", None) or getattr(t, "inputSchema", None)},
            } for t in tools]
            print(f"MCP connected: {', '.join(sorted(tool_names))}")
        yield


app = FastAPI(lifespan=lifespan)


async def call_tool(name, npc_id):
    if name not in tool_names:
        return f"Unknown tool '{name}'."
    # The agent always passes the right npc_id, whatever the model wrote
    result = await mcp_session.call_tool(name, {"npc_id": npc_id})
    return "\n".join(c.text for c in result.content if hasattr(c, "text"))


# ---------------------------------------------------------------------------
# Deciding
# ---------------------------------------------------------------------------
async def decide_direct(state, legal):
    result = await client.chat(
        model=MODEL, messages=build_messages(state), format=build_schema(legal),
        options={"temperature": 0.4, "num_predict": NUM_PREDICT}, keep_alive="30m")
    return json.loads(result.message.content), []


async def decide_with_mcp(npc_id, state, legal):
    messages = [
        {"role": "system", "content": SYSTEM_PROMPT + MCP_INSTRUCTIONS},
        {"role": "user", "content": f'You control npc_id "{npc_id}". Use the tools to look at your situation.'},
    ]
    used = []

    # 1. Let the model choose which tools to call
    for _ in range(MAX_TOOL_ROUNDS):
        r = await client.chat(model=MODEL, messages=messages, tools=ollama_tools,
                              options={"temperature": 0.4, "num_predict": TOOL_NUM_PREDICT},
                              keep_alive="30m")
        calls = r.message.tool_calls or []
        if not calls:
            break
        messages.append({
            "role": "assistant", "content": r.message.content or "",
            "tool_calls": [{"function": {"name": c.function.name, "arguments": c.function.arguments}} for c in calls],
        })
        for c in calls:
            name = c.function.name
            if name in used:
                continue
            messages.append({"role": "tool", "tool_name": name, "content": await call_tool(name, npc_id)})
            used.append(name)

    # 2. Make sure the decision is based on enough information
    needed = ["get_npc_state", "get_legal_actions"]
    if "MOVEANDSHOOT" in legal:
        needed.append("get_firing_options")
    if "TAKECOVER" in legal:
        needed.append("get_cover_options")
    for name in needed:
        if name not in used:
            messages.append({"role": "user", "content": f"[{name}]\n{await call_tool(name, npc_id)}"})
            used.append("auto:" + name)

    # 3. Final answer, restricted to the legal actions
    messages.append({"role": "user", "content": "Now decide. Answer with JSON only."})
    final = await client.chat(model=MODEL, messages=messages, format=build_schema(legal),
                              options={"temperature": 0.4, "num_predict": NUM_PREDICT},
                              keep_alive="30m")
    return json.loads(final.message.content), used


@app.get("/snapshot/{npc_id}")
def get_snapshot(npc_id: str):
    if npc_id not in snapshots:
        raise HTTPException(status_code=404, detail="no state yet")
    return snapshots[npc_id]


@app.post("/decide")
async def decide(request: Request):
    state = await request.json()
    npc_id = f"team{state.get('npcTeam', 0)}"
    state["recentDecisions"] = list(history[npc_id])   # the model has no memory, so we tell it
    snapshots[npc_id] = state
    legal = state.get("legalActions") or ["HOLDOUT"]
    version = state.get("stateVersion", 0)

    start = time.perf_counter()
    try:
        if USE_MCP and mcp_session is not None:
            decision, used = await decide_with_mcp(npc_id, state, legal)
        else:
            decision, used = await decide_direct(state, legal)
    except Exception as e:
        print(f"Model error: {e}")
        decision, used = {"reason": "fallback: model error", "choice": "HOLDOUT", "choiceID": 0}, []

    seconds = time.perf_counter() - start
    history[npc_id].append(decision["choice"])
    decision["stateVersion"] = version
    decision["toolsCalled"] = used

    print(f"[{npc_id} v{version}] {seconds:.2f}s tools={used} "
          f"-> {decision['choice']} {decision['choiceID']} | {decision['reason']}")
    return decision


if __name__ == "__main__":
    print(f"Warming up {MODEL} ({PROMPT_VERSION}, MCP {'on' if USE_MCP else 'off'})...")
    ollama.chat(model=MODEL, messages=[{"role": "user", "content": "hi"}], keep_alive="30m")
    print("Model loaded.")
    uvicorn.run(app, host="127.0.0.1", port=8000)