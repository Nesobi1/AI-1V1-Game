
import math

MODEL = "qwen2.5:7b"
PROMPT_VERSION = "v11-purpose"

DAMAGE_PER_HIT = 10
BURST_SIZE = 3

CLOSE_RANGE = 20      # enemy closer than this = close
FAR_RANGE = 40        # enemy farther than this = far
SHORT_WALK = 8        # walks up to this = short
LONG_WALK = 20        # walks over this = long
MOVE_MARGIN = 3       # distance changes smaller than this count as "no change"
MAX_OPTIONS = 4       # options shown per list (shortest walks first, duplicates removed)
NUM_PREDICT = 80      # max tokens the model may write (keeps answers short and fast)

SYSTEM_PROMPT = """You are the tactical brain of one soldier in a 1v1 cover shooter with a flag.
Each hit deals 10 damage. An attack fires up to 3 shots.
Each turn you get a briefing: your role, the time left, the capture progress, you, the enemy, and your options.
Trust the briefing exactly as written: it states who is in cover, who is reloading, how far apart you are, and how many hits each side can survive.
Every walk, to a firing position, a cover or the flag, is done in the open and exposes you while you move.

ROLES
ATTACKER: you win ONLY by standing on the flag for the full capture time (see the briefing) before the timer runs out.
  You cannot win by hiding. Every second you wait is a second the defender gets for free, and capture progress drains while you are off the flag.
  Ways to win: weaken or kill the defender, then CAPTURE; or CAPTURE while the defender is far from the flag, reloading, or badly hurt.
  If the defender is dead, choose CAPTURE every turn until you win.
  Once you are on the flag, keep choosing CAPTURE unless you are about to die.
DEFENDER: you win when the timer runs out or the attacker dies.
  Waiting in good cover is fine for you, as long as the attacker is not on or near the flag.
  If the attacker is on the flag or close to it, you must stop him: shoot him or push toward him.

ACTIONS
- MOVEANDSHOOT (choiceID = the number of a firing position, F2 -> 2): walk to that spot and fire.
  Good when the enemy is exposed, reloading, or can be defeated by this attack, and the walk is short.
  Bad when you are nearly dead and exposed, or when a long walk ends close to an enemy who can shoot back.
- TAKECOVER (choiceID = the number of a cover position, C3 -> 3): leave your current spot and walk to that cover.
  Good when you are OUT IN THE OPEN and in danger, or when you have no bullets and the enemy is close.
  Every cover move is a walk in the open: only take it if it improves your position for your goal.
  For the attacker, a cover that moves TOWARD the flag is progress. For the defender, a cover near the flag guards it.
  A cover that FALLS BACK buys distance. A cover that PUSHES gets closer to the enemy.
- RELOAD (choiceID = number of bullets to load): 0.5 seconds per bullet, you cannot shoot meanwhile.
  Good when you are behind cover and not full. Dangerous in the open with the enemy close.
- HOLDOUT (choiceID = 0): stay where you are for 2 seconds and do nothing else.
  Good for the defender behind cover. For the attacker it wastes time and should be rare.
- CAPTURE (attacker only, choiceID = 0): walk onto the flag and stand there for 3 seconds, then decide again.
  Choosing it again while on the flag keeps capturing. Standing on the flag is usually OUT IN THE OPEN.
- CONTINUE (choiceID = 0): keep doing your current action.
  Choosing anything else cancels the current action where it is.

HOW TO DECIDE
1. Your goal and the time: read the GOAL and TIME lines first.
2. Danger: are you exposed, low on health, out of bullets, or is the enemy approaching?
3. Opportunity: is the enemy exposed, reloading, retreating, far from the flag, or close to defeat?
Leaving cover is a risk that must buy you something. For the attacker, getting closer to the flag or damaging the defender always buys something.
With no bullets: behind cover, RELOAD; in the open with the enemy close, TAKECOVER first.
Look at your recent decisions.
  ATTACKER: repeating HOLDOUT, or hopping between covers that do not move you toward the flag, wastes time.
  DEFENDER: holding the same good cover is fine. Moving between covers only makes sense to guard the flag or escape danger.
The STRAIGHT FIGHT line tells you who would win if you both simply traded shots right now. Use it with everything else.
Compare at least two real options before choosing.

Answer with JSON. In "reason", write ONE short sentence (at most 20 words) using facts from the briefing. Then give choice and choiceID matching that sentence."""



def hits_to_die(health):
    return max(0, math.ceil(health / DAMAGE_PER_HIT))


def range_word(d):
    if d < CLOSE_RANGE:
        return "close"
    if d > FAR_RANGE:
        return "far"
    return "medium"


def walk_text(walk):
    if walk < 1:
        return "shoot from where you stand"
    label = "short" if walk <= SHORT_WALK else ("long" if walk > LONG_WALK else "medium")
    return f"{walk:.0f}-unit walk ({label}) in the open"


def end_text(d):
    text = f"ends {d:.0f} from the enemy ({range_word(d)}"
    if d < CLOSE_RANGE:
        text += ": the enemy can reach or flank this spot quickly"
    return text + ")"


def flag_text(option_flag, my_flag):
    if option_flag < 0:
        return "."
    if my_flag < 0:
        return f", {option_flag:.0f} from the flag."
    if option_flag < my_flag - MOVE_MARGIN:
        way = "moves TOWARD the flag"
    elif option_flag > my_flag + MOVE_MARGIN:
        way = "moves AWAY from the flag"
    else:
        way = "same distance to the flag"
    return f", {way} (ends {option_flag:.0f} from it)."


def direction_text(option_dist, my_dist):
    if option_dist < my_dist - MOVE_MARGIN:
        return "PUSHES toward the enemy"
    if option_dist > my_dist + MOVE_MARGIN:
        return "FALLS BACK from the enemy"
    return "keeps the same distance"


def movement_text(change):
    if change < -MOVE_MARGIN:
        return f"APPROACHING you (came {abs(change):.0f} units closer)"
    if change > MOVE_MARGIN:
        return f"RETREATING (moved {change:.0f} units away)"
    return "holding position"


def pick_options(options, extra_key=None):
    """Shortest walks first, drop options with identical numbers, keep MAX_OPTIONS.
    IDs are untouched, so choiceID still points into Unity's original list."""
    seen, result = set(), []
    for o in sorted(options, key=lambda o: o.get("distance", 0)):
        key = (round(o.get("distance", 0), 1), round(o.get("distanceFromEnemy", 0), 1))
        if extra_key:
            key += (round(o.get(extra_key, 0), 2),)
        if key in seen:
            continue
        seen.add(key)
        result.append(o)
        if len(result) >= MAX_OPTIONS:
            break
    return result


ACTION_NAMES = {
    "RELOAD": "reloading",
    "MOVEANDSHOOT": "moving to a firing position",
    "TAKECOVER": "moving to cover",
    "HOLDOUT": "holding position",
}


def objective_lines(s):
    role = s.get("role") or ""
    lines = []
    if role:
        time_left = s.get("timeLeft", -1)
        progress, needed = s.get("captureProgress", 0), s.get("captureTime", 10)
        remaining = max(0.0, needed - progress)
        slack = time_left - remaining
        me_flag, enemy_flag = s.get("myDistanceToFlag", -1), s.get("enemyDistanceToFlag", -1)

        if role == "ATTACKER":
            lines.append(f"YOUR GOAL (ATTACKER): stand on the flag for {needed:.0f}s in total before time runs out.")
            lines.append(f"     TIME: {time_left:.0f}s left. Capture {progress:.1f} of {needed:.0f}s, still need {remaining:.0f}s on the flag.")
            if slack < 30:
                lines.append("     LAST CHANCE: there is barely enough time left. Only CAPTURE can still win.")
            elif slack < 70:
                lines.append("     TIME IS RUNNING OUT: you must be heading for the flag now.")
            else:
                lines.append("     You still have time, but every second you wait helps the defender.")
        else:
            lines.append("YOUR GOAL (DEFENDER): keep the attacker off the flag until time runs out, or kill him.")
            lines.append(f"     TIME: {time_left:.0f}s left. Attacker's capture {progress:.1f} of {needed:.0f}s.")
            if s.get("enemyOnFlag"):
                lines.append(f"     DANGER: the attacker is ON THE FLAG and wins in {remaining:.0f}s unless you stop him.")
            elif progress > 0:
                lines.append("     The attacker has started capturing before: keep him away from the flag.")

        me_text = "you are ON THE FLAG" if s.get("meOnFlag") else f"you are {me_flag:.0f} units from the flag ({range_word(me_flag)})"
        if enemy_flag < 0:
            enemy_text = "the enemy is dead"
        elif s.get("enemyOnFlag"):
            enemy_text = "the enemy is ON THE FLAG"
        else:
            enemy_text = f"the enemy is {enemy_flag:.0f} units from the flag"
        lines.append(f"     Flag: {me_text}; {enemy_text}.")

    recent = s.get("recentDecisions") or []
    if recent:
        lines.append(f"     Your last decisions (oldest first): {', '.join(recent)}.")
    if lines:
        lines.append("")
    return lines


def section_you_enemy(s):
    """YOU, ENEMY and STRAIGHT FIGHT."""
    lines = []
    my_dist = s.get("distanceFromEnemy", -1)
    ammo, max_ammo = s.get("ammo", 0), s.get("maxAmmo", 0)

    health = s.get("health", 0)
    you = f"YOU: {health:.0f} health, can survive {hits_to_die(health)} more hits."
    if s.get("healthChange", 0) < 0:
        you += f" You just LOST {abs(s['healthChange']):.0f} health."
    lines.append(you)

    if s.get("isBehindCover"):
        leaving = "MOVEANDSHOOT, TAKECOVER and CAPTURE" if "CAPTURE" in s.get("legalActions", []) else "MOVEANDSHOOT and TAKECOVER"
        lines.append("     You ARE behind cover (protected). HOLDOUT, RELOAD and CONTINUE keep you here;"
                     f" {leaving} mean leaving this cover.")
    else:
        lines.append("     You are OUT IN THE OPEN (exposed).")

    if ammo <= 0:
        lines.append(f"     You have NO bullets ({ammo}/{max_ammo}). You CANNOT shoot until you reload.")
    else:
        low = " (low)" if ammo <= BURST_SIZE else ""
        lines.append(f"     Bullets: {ammo}/{max_ammo}{low}. A full reload takes {s.get('timeToReloadFull', 0):.1f}s.")

    stress = s.get("stress", 0)
    stress_word = "HIGH" if stress >= 0.6 else ("medium" if stress >= 0.3 else "low")
    lines.append(f"     Stress: {stress_word}.")

    current = s.get("currentAction", "NONE")
    if current == "RELOAD":
        lines.append(f"     You are currently reloading ({ammo}/{max_ammo} loaded so far, "
                     f"{s.get('timeToReloadFull', 0):.1f}s left to full). Switching action stops the reload.")
    elif current and current != "NONE":
        lines.append(f"     You are currently {ACTION_NAMES.get(current, current)}. Switching action cancels it.")
    else:
        lines.append("     You are currently idle.")

    lines.append("")
    if my_dist < 0:
        lines.append("ENEMY: DEAD. Nothing can shoot you anymore." if s.get("role") else "ENEMY: none visible.")
    else:
        eh = s.get("enemyHealth", 0)
        lines.append(f"ENEMY: {eh:.0f} health, needs {hits_to_die(eh)} more hits to defeat.")
        lines.append("       Enemy IS behind cover." if s.get("isEnemyBehindCover")
                     else "       Enemy is OUT IN THE OPEN.")
        lines.append("       Enemy IS RELOADING right now (cannot shoot)." if s.get("isEnemyReloading")
                     else "       Enemy is not reloading.")
        lines.append(f"       Distance: {my_dist:.0f} units ({range_word(my_dist)}). "
                     f"Enemy is {movement_text(s.get('distanceFromEnemyChange', 0))}.")

        mine, theirs = hits_to_die(eh), hits_to_die(health)
        if mine < theirs:
            verdict = "you would likely WIN"
        elif mine > theirs:
            verdict = "you would likely LOSE"
        else:
            verdict = "it is even"
        lines.append("")
        lines.append(f"STRAIGHT FIGHT: you need {mine} hits on the enemy, the enemy needs {theirs} hits on you. "
                     f"If you both just traded shots now, {verdict}.")
    return lines


def section_firing(s):
    lines = []
    my_dist = s.get("distanceFromEnemy", -1)
    ammo = s.get("ammo", 0)
    fire = s.get("viableLosPositions") or []
    if ammo > 0 and fire:
        lines.append("FIRING POSITIONS (for MOVEANDSHOOT, shortest walk first):")
        shots = min(BURST_SIZE, ammo)
        for p in pick_options(fire, "hitRateChance"):
            num = "F" + p["id"].replace("firepos", "")
            hit = p.get("hitRateChance", 0)
            expected = hit * shots
            line = (
                f"  {num}: {walk_text(p.get('distance', 0))}, "
                f"{direction_text(p.get('distanceFromEnemy', 0), my_dist)}, "
                f"{end_text(p.get('distanceFromEnemy', 0))}. "
                f"{hit*100:.0f}% hit chance, about {expected:.1f} of {shots} shots land"
                + (f" (only {shots} because of your bullets)." if shots < BURST_SIZE else ".")
            )
            if my_dist >= 0 and expected >= hits_to_die(s.get("enemyHealth", 0)):
                line += " This attack will LIKELY DEFEAT the enemy."
            lines.append(line)
    else:
        lines.append("FIRING POSITIONS: none usable.")
    return lines


def section_cover(s):
    lines = []
    my_dist = s.get("distanceFromEnemy", -1)
    cover = s.get("viableCoverPositions") or []
    if cover:
        lines.append("COVER POSITIONS (for TAKECOVER, shortest walk first):")
        for p in pick_options(cover):
            num = "C" + p["id"].replace("coverpos", "")
            walk = p.get("distance", 0)
            label = "short" if walk <= SHORT_WALK else ("long" if walk > LONG_WALK else "medium")
            lines.append(
                f"  {num}: {walk:.0f}-unit walk ({label}) in the open, "
                f"{direction_text(p.get('distanceFromEnemy', 0), my_dist)}, "
                f"{end_text(p.get('distanceFromEnemy', 0))}"
                + flag_text(p.get("distanceToFlag", -1), s.get("myDistanceToFlag", -1))
            )
    else:
        lines.append("COVER POSITIONS: none.")
    return lines


def section_legal(s):
    return [f"LEGAL ACTIONS: {', '.join(s.get('legalActions', []))}"]


def build_briefing(s):
    """The full briefing (used when MCP is off, and by the test runner)."""
    lines = objective_lines(s)
    lines += section_you_enemy(s)
    lines += [""] + section_firing(s)
    lines += [""] + section_cover(s)
    lines += [""] + section_legal(s)
    return "\n".join(lines)


def build_schema(legal):
    return {
        "type": "object",
        "properties": {
            "reason": {"type": "string"},
            "choice": {"type": "string", "enum": legal},
            "choiceID": {"type": "integer"},
        },
        "required": ["reason", "choice", "choiceID"],
    }


def build_messages(state):
    return [
        {"role": "system", "content": SYSTEM_PROMPT},
        {"role": "user", "content": build_briefing(state)},
    ]