

import argparse
import json
import os
import time
from collections import Counter, defaultdict
from datetime import datetime

import ollama

from bridge import MODEL, NUM_PREDICT, PROMPT_VERSION, build_briefing, build_messages, build_schema

HERE = os.path.dirname(os.path.abspath(__file__))


def ask(model, state, temperature):
    start = time.perf_counter()
    result = ollama.chat(
        model=model,
        messages=build_messages(state),
        format=build_schema(state["legalActions"]),
        options={"temperature": temperature, "num_predict": NUM_PREDICT},
        keep_alive="30m",
    )
    seconds = time.perf_counter() - start
    answer = json.loads(result.message.content)
    return answer, seconds


def is_accepted(answer, accept):
    for a in accept:
        if ":" in a:
            action, cid = a.split(":", 1)
            if answer["choice"] == action and str(answer["choiceID"]) == cid:
                return True
        elif answer["choice"] == a:
            return True
    return False


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--runs", type=int, default=10)
    p.add_argument("--only", nargs="*", default=None, help="scenario id prefixes, e.g. 04 08")
    p.add_argument("--model", default=MODEL)
    p.add_argument("--temperature", type=float, default=0.4)
    p.add_argument("--file", default="scenarios.json", help="scenario file to run")
    p.add_argument("--show-briefing", action="store_true", help="print what the model actually reads")
    args = p.parse_args()

    with open(os.path.join(HERE, args.file), encoding="utf-8") as f:
        scenarios = json.load(f)
    if args.only:
        scenarios = [s for s in scenarios if any(s["id"].startswith(o) for o in args.only)]

    out = []

    def say(line=""):
        print(line)
        out.append(line)

    say(f"Model {args.model}   prompt {PROMPT_VERSION}   temperature {args.temperature}   runs per scenario {args.runs}")
    say(f"Started {datetime.now():%Y-%m-%d %H:%M:%S}")
    say()

    total_scored, total_ok, all_times = 0, 0, []

    for sc in scenarios:
        counts = Counter()
        reasons = defaultdict(list)
        times = []
        errors = 0
        ok = 0

        for _ in range(args.runs):
            try:
                answer, seconds = ask(args.model, sc["state"], args.temperature)
            except Exception as e:
                errors += 1
                reasons["ERROR"].append(str(e))
                counts["ERROR"] += 1
                continue
            key = f"{answer['choice']}:{answer['choiceID']}"
            counts[key] += 1
            reasons[key].append(answer.get("reason", ""))
            times.append(seconds)
            if sc["accept"] and is_accepted(answer, sc["accept"]):
                ok += 1

        all_times += times
        say("=" * 78)
        say(f"{sc['id']}")
        say(f"  Tests:  {sc['tests']}")
        say(f"  Legal:  {', '.join(sc['state']['legalActions'])}")
        if args.show_briefing:
            say("  Briefing:")
            for line in build_briefing(sc["state"]).splitlines():
                say("    | " + line)
        if sc["accept"]:
            valid = args.runs - errors
            total_scored += valid
            total_ok += ok
            say(f"  Score:  {ok}/{valid} accepted   (accept = {', '.join(sc['accept'])})")
        else:
            say("  Score:  not scored (fill in 'accept' in scenarios.json)")
        if times:
            say(f"  Time:   avg {sum(times)/len(times):.2f}s   max {max(times):.2f}s")
        say("  Answers:")
        for key, n in counts.most_common():
            say(f"    {n}x  {key}")
            say(f"         e.g. \"{reasons[key][0]}\"")
        say()

    say("=" * 78)
    if total_scored:
        say(f"TOTAL SCORE: {total_ok}/{total_scored} accepted ({100*total_ok/total_scored:.0f}%)")
    if all_times:
        say(f"Average latency: {sum(all_times)/len(all_times):.2f}s")

    os.makedirs(os.path.join(HERE, "results"), exist_ok=True)
    name = f"{datetime.now():%Y-%m-%d_%H-%M-%S}_{args.model.replace(':', '-')}_{PROMPT_VERSION}.txt"
    with open(os.path.join(HERE, "results", name), "w", encoding="utf-8") as f:
        f.write("\n".join(out))
    print(f"\nSaved to results/{name}")


if __name__ == "__main__":
    main()