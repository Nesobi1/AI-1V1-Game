
import json
import sys
import urllib.error
import urllib.request

try: 
    from mcp.server.mcpserver import MCPServer as FastMCP
except ImportError: 
    from mcp.server.fastmcp import FastMCP

from briefing import (objective_lines, section_cover, section_firing, section_legal,
                      section_you_enemy)

BRIDGE_URL = "http://127.0.0.1:8000"

mcp = FastMCP("npc-tactics")


def load_state(npc_id: str):
    try:
        with urllib.request.urlopen(f"{BRIDGE_URL}/snapshot/{npc_id}", timeout=3) as r:
            return json.loads(r.read().decode("utf-8")), None
    except urllib.error.HTTPError as e:
        return None, f"No state stored for npc '{npc_id}' (HTTP {e.code})."
    except Exception as e:
        return None, f"Could not reach the bridge: {e}"


def describe(npc_id: str, *sections):
    state, error = load_state(npc_id)
    if error:
        return error
    lines = []
    for section in sections:
        lines += section(state)
    return "\n".join(lines).strip()


@mcp.tool()
def get_npc_state(npc_id: str) -> str:
    """Your own situation and the enemy's: role and objective, health, bullets, stress,
    cover, what you are doing now, enemy health, cover, reloading, distance and movement,
    and who would win a straight fight. Call this first."""
    return describe(npc_id, objective_lines, section_you_enemy)


@mcp.tool()
def get_legal_actions(npc_id: str) -> str:
    """The actions you are allowed to choose right now. Only these will be accepted."""
    return describe(npc_id, section_legal)


@mcp.tool()
def get_firing_options(npc_id: str) -> str:
    """Firing positions for MOVEANDSHOOT (F0, F1, ...): walk length, whether it pushes
    toward the enemy, how close it ends to the enemy, and the hit chance."""
    return describe(npc_id, section_firing)


@mcp.tool()
def get_cover_options(npc_id: str) -> str:
    """Cover positions for TAKECOVER (C0, C1, ...): walk length, whether it pushes or
    falls back, and how far it ends from the enemy and from the flag."""
    return describe(npc_id, section_cover)


if __name__ == "__main__":
    print("npc-tactics MCP server starting (stdio)", file=sys.stderr)
    mcp.run()
