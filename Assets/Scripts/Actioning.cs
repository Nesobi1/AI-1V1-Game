using NUnit.Framework;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Unity.Burst.Intrinsics;
using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Networking;
using Random = UnityEngine.Random;
using Range = UnityEngine.RangeAttribute;

public class Actioning : MonoBehaviour
{
    [SerializeField] int team = 0;
    [SerializeField] float health = 100f;
    [SerializeField] int ammo;
    [SerializeField] int maxAmmo;
    [SerializeField] GameObject enemy;
    [SerializeField] GameObject tracer;
    [SerializeField] LayerMask layerMask;
    [SerializeField] GameObject covers;

    [SerializeField] float minSendGap;
    [SerializeField] PositionSettings search = new PositionSettings();
    [SerializeField] bool showHud = true;

    [SerializeField] float baseStressModifier;
    [SerializeField] float baseStressIncrease;
    [SerializeField] float baseStressDecrease;
    [SerializeField] float stressGrowth;
    [SerializeField] float stressReduction;
    [SerializeField] float stressCap;
    float stressModifier;
    float stressChange;
    float stress;

    bool stressCapReached;
    bool stressCapUsed;

    bool healthCapReached;
    bool healthCapUsed;
    float healthChange;
    float enemyHealthChange;

    float angleOfShot;

    String currentAction;
    int stateVersion;
    bool stateSent;
    bool shouldSendState;
    NPCState lastState;
    float lastSendTime;
    float timeTillLastState;

    bool isReloading;
    bool calmDown;

    Coroutine currentCoroutine;



    NavMeshAgent agent;

    bool actionFree;

    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        lastState = BuildState();
        exitAction();
        agent = GetComponent<NavMeshAgent>();

        lastSendTime = -999f;
        stateVersion = 0;
        stressModifier = baseStressModifier;
        angleOfShot = 5f;
    }

    // Update is called once per frame
    void Update()
    {
        if (MatchOver)
        {
            if (currentCoroutine != null)
            {
                StopCoroutine(currentCoroutine);
                currentCoroutine = null;
                agent.ResetPath();
            }
            return;
        }

        /*
        if(actionFree)
        {
            actionFree = false;
            StartCoroutine(ChooseAndPerformAction());
        }
        
        */
        if (!stateSent && actionFree && Time.time - lastSendTime >= minSendGap)
        {
            shouldSendState = true;
        }
        if (stressCapReached && !stressCapUsed)
        {
            stressCapUsed = true;
            shouldSendState = true;
        }
        if (healthCapReached && !healthCapUsed)
        {
            healthCapUsed = true;
            shouldSendState = true;
        }

        if (shouldSendState)
        {
            StartCoroutine(SendState());
        }



        if (calmDown)
        {
            decreaseStress();
        }
    }



    NPCState BuildState()
    {

        float distance = FindDistanceFromEnemy();
        Actioning enemyScript = enemy != null ? enemy.GetComponent<Actioning>() : null;
        MatchManager match = MatchManager.Instance;
        List<String> legalActions = new List<String>();
        List<LosPosition> viableLosPositions = FindLineOfSightPositions();
        List<CoverPosition> viableCoverPositions = FindViableCoverPositions();
        legalActions.Add("HOLDOUT");
        if (!actionFree)
        {
            legalActions.Add("CONTINUE");
        }
        if (ammo > 0 && viableLosPositions.Count > 0)
        {
            legalActions.Add("MOVEANDSHOOT");
        }
        if (viableCoverPositions.Count > 0)
        {
            legalActions.Add("TAKECOVER");
        }
        if (ammo < maxAmmo)
        {
            legalActions.Add("RELOAD");
        }
        if (IsAttacker)
        {
            legalActions.Add("CAPTURE");
        }

        NPCState state = new NPCState
        {
            npcTeam = team,
            stateVersion = ++stateVersion,
            timeTillLastState = Time.time - timeTillLastState,

            currentAction = currentAction,

            isEnemyBehindCover = IsEnemyBehindCover(),
            isEnemyReloading = enemyScript != null && enemyScript.isReloading,
            isBehindCover = IsBehindCover(),
            distanceFromEnemy = Mathf.Round(distance * 10f) / 10f,
            distanceFromEnemyChange = (lastState == null || distance < 0f || lastState.distanceFromEnemy < 0f) ? 0 : Mathf.Round(distance * 10f) / 10f - lastState.distanceFromEnemy,

            timeToReloadFull = (maxAmmo - ammo) * 0.5f,

            ammo = ammo,
            maxAmmo = maxAmmo,
            health = health,
            healthChange = lastState == null ? 0 : health - lastState.health,
            enemyHealth = enemyScript != null ? enemyScript.health : 0f,
            stress = Mathf.Round(stress * 10f) / 10f,
            stressChange = lastState == null ? 0 : Mathf.Round(stress * 10f) / 10f - lastState.stress,

            viableLosPositions = viableLosPositions,
            viableCoverPositions = viableCoverPositions,

            legalActions = legalActions,

            role = match == null ? "" : (IsAttacker ? "ATTACKER" : "DEFENDER"),
            timeLeft = match == null ? -1f : Mathf.Round(match.TimeLeft),
            captureProgress = match == null ? 0f : Mathf.Round(match.CaptureProgress * 10f) / 10f,
            captureTime = match == null ? 0f : match.CaptureTime,
            myDistanceToFlag = FlagDistance(transform.position),
            enemyDistanceToFlag = enemy == null ? -1f : FlagDistance(enemy.transform.position),
            enemyOnFlag = match != null && enemy != null && match.IsOnFlag(enemy.transform.position),
            meOnFlag = match != null && match.IsOnFlag(transform.position),
        };

        timeTillLastState = Time.time;
        lastState = state;
        return state;
    }

    void PerformAction(String choice, int choiceID)
    {

        switch (choice)
        {
            case "MOVEANDSHOOT":
                enterAction("MOVEANDSHOOT", MoveAndShoot(lastState.viableLosPositions[choiceID].getPosition()));
                break;
            case "TAKECOVER":
                enterAction("TAKECOVER", TakeCover(lastState.viableCoverPositions[choiceID].getPosition()));
                break;
            case "RELOAD":
                enterAction("RELOAD", Reload(choiceID));
                break;
            case "HOLDOUT":
                enterAction("HOLDOUT", Holdout());
                break;
            case "CONTINUE":
                break;
        }
    }

    string ValidateAndPerform(NPCResponse r)
    {
        if (MatchOver)
        {
            return "IGNORED (match over)";
        }

        if (lastState.legalActions == null || !lastState.legalActions.Contains(r.choice))
        {
            enterAction("HOLDOUT", Holdout());
            return $"REJECTED ({r.choice} was not legal) -> HOLDOUT";
        }

        switch (r.choice)
        {
            case "MOVEANDSHOOT":
                {
                    if (enemy == null)
                    {
                        enterAction("HOLDOUT", Holdout());
                        return "REJECTED (no enemy to shoot) -> HOLDOUT";
                    }
                    if (ammo <= 0)
                    {
                        enterAction("HOLDOUT", Holdout());
                        return "REJECTED (no ammo) -> HOLDOUT";
                    }
                    if (r.choiceID < 0 || r.choiceID >= lastState.viableLosPositions.Count)
                    {
                        enterAction("HOLDOUT", Holdout());
                        return $"REJECTED (firepos{r.choiceID} does not exist) -> HOLDOUT";
                    }

                    Vector3 pos = lastState.viableLosPositions[r.choiceID].getPosition();
                    if (!HasLineOfSightFrom(pos))
                    {
                        // The enemy got out of sight: never redirect an attack, re-plan instead
                        shouldSendState = true;
                        return $"CANCELLED (firepos{r.choiceID} lost sight of the enemy) -> new decision";
                    }

                    enterAction("MOVEANDSHOOT", MoveAndShoot(pos));
                    return "PERFORMED";
                }

            case "TAKECOVER":
                {
                    if (r.choiceID < 0 || r.choiceID >= lastState.viableCoverPositions.Count)
                    {
                        enterAction("HOLDOUT", Holdout());
                        return $"REJECTED (coverpos{r.choiceID} does not exist) -> HOLDOUT";
                    }

                    CoverPosition chosen = lastState.viableCoverPositions[r.choiceID];
                    if (enemy == null || IsCoverStillValid(chosen.getPosition()))
                    {
                        enterAction("TAKECOVER", TakeCover(chosen.getPosition()));
                        return "PERFORMED";
                    }

                    // Keep the intent, fix the spot: the nearest cover that is hidden right now
                    CoverPosition best = null;
                    foreach (CoverPosition c in FindViableCoverPositions())
                    {
                        if (best == null || c.distance < best.distance)
                            best = c;
                    }

                    if (best != null)
                    {
                        enterAction("TAKECOVER", TakeCover(best.getPosition()));
                        return $"ADJUSTED ({chosen.id} became exposed, used nearest hidden cover)";
                    }

                    enterAction("HOLDOUT", Holdout());
                    shouldSendState = true;
                    return $"INVALIDATED ({chosen.id} exposed, no hidden cover left) -> HOLDOUT + new decision";
                }

            case "RELOAD":
                {
                    if (isReloading)
                        return "CONTINUED (already reloading)";

                    int missing = maxAmmo - ammo;
                    if (missing <= 0)
                    {
                        enterAction("HOLDOUT", Holdout());
                        return "REJECTED (already full) -> HOLDOUT";
                    }

                    // 0, negative or too many bullets means: reload to full
                    int amount = (r.choiceID < 1 || r.choiceID > missing) ? missing : r.choiceID;
                    enterAction("RELOAD", Reload(amount));
                    return amount == r.choiceID ? "PERFORMED" : $"PERFORMED (reload {r.choiceID} -> {amount})";
                }

            case "HOLDOUT":
                enterAction("HOLDOUT", Holdout());
                return "PERFORMED";

            case "CAPTURE":
                if (!IsAttacker)
                {
                    enterAction("HOLDOUT", Holdout());
                    return "REJECTED (only the attacker can capture) -> HOLDOUT";
                }
                enterAction("CAPTURE", Capture());
                return "PERFORMED";

            case "CONTINUE":
                return actionFree ? "CONTINUED (nothing was running)" : "CONTINUED";

            default:
                enterAction("HOLDOUT", Holdout());
                return $"REJECTED (unknown action {r.choice}) -> HOLDOUT";
        }
    }


    bool HasLineOfSightFrom(Vector3 groundPos)
    {
        return HasClearShotFrom(groundPos + Vector3.up * CenterHeight);
    }

    bool IsCoverStillValid(Vector3 groundPos)
    {
        return IsHiddenAt(groundPos);
    }

    //HELPER ACTION
    void Move(Vector3 pos)
    {
        agent.SetDestination(pos);
    }

    //HELPER ACTION
    bool HasArrived()
    {
        return !agent.pathPending && agent.remainingDistance <= agent.stoppingDistance;
    }

    List<LosPosition> rotateCheck(int side)
    {
        List<LosPosition> possibleRays = new List<LosPosition>();
        Vector3 enemyPos = enemy.transform.position;
        Vector3 toMe = Flat(transform.position - enemyPos);
        if (toMe.sqrMagnitude < 0.01f)
        {
            return possibleRays;
        }

        Vector3 direction = toMe.normalized;
        int counter = 0;

        for (int i = 0; i <= search.maxSweepAngle && possibleRays.Count < search.maxPerSide; i++)
        {
            Vector3 rayDirection = Quaternion.Euler(0f, i * side, 0f) * direction;
            float pointDistanceBase = Vector3.Dot(toMe, rayDirection);

            if (pointDistanceBase <= 0)
            {
                counter = 0;
                continue;
            }

            if (Physics.Raycast(enemyPos, rayDirection, out RaycastHit hit, pointDistanceBase, layerMask))
            {
                if (search.drawDebug) Debug.DrawRay(enemyPos, rayDirection * hit.distance, Color.red, 5f);
                counter = 0;
                continue;
            }

            if (search.drawDebug) Debug.DrawRay(enemyPos, rayDirection * pointDistanceBase, Color.green, 5f);
            counter++;

            if (counter == 5)
            {
                counter = 0;

                Vector3 middleDirection = Quaternion.Euler(0f, (i - 2) * side, 0f) * direction;
                Vector3 finalPos = enemyPos + middleDirection * Vector3.Dot(toMe, middleDirection);

                if (TryMakeFiringPosition(finalPos, out LosPosition firingPosition))
                {
                    possibleRays.Add(firingPosition);
                    i += search.angleSkip;
                }
            }
        }

        return possibleRays;
    }

    bool TryMakeFiringPosition(Vector3 candidateCenter, out LosPosition result)
    {
        result = null;

        if (!NavMesh.SamplePosition(Ground(candidateCenter), out NavMeshHit hit, search.navSnapDistance, NavMesh.AllAreas))
        {
            return false;                               
        }

        Vector3 ground = hit.position;
        Vector3 body = ground + Vector3.up * CenterHeight;

        float endDistance = FlatDistance(body, enemy.transform.position);
        if (endDistance < search.minEndDistance)
        {
            return false;  
        }

        if (!HasClearShotFrom(body))
        {
            return false;  
        }

        float walk = PathLength(ground);
        if (walk < 0f)
        {
            return false;  
        }

        float hitChance = HitChanceFromPosition(body) * VisibleFraction(body, enemy.transform.position);
        result = new LosPosition("", ground, walk, endDistance, hitChance);
        if (search.drawDebug) Debug.DrawLine(ground, ground + Vector3.up * 10f, Color.yellow, 5f);
        return true;
    }

    float FindDistanceFromEnemy()
    {
        if (enemy == null)
        {
            return -1f;
        }
        return (enemy.transform.position - transform.position).magnitude;
    }

    bool IsBehindCover()
    {
        if (enemy == null)
        {
            return true;
        }
        if (Physics.Raycast(transform.position, enemy.transform.position - transform.position, Mathf.Min(10f, (enemy.transform.position - transform.position).magnitude), layerMask))
        {
            return true;
        }
        return false;
    }

    bool IsEnemyBehindCover()
    {
        if (enemy == null)
        {
            return false;
        }
        if (Physics.Raycast(enemy.transform.position, transform.position - enemy.transform.position, Mathf.Min(10f, (transform.position - enemy.transform.position).magnitude), layerMask))
        {
            return true;
        }
        return false;
    }

    List<LosPosition> FindLineOfSightPositions()
    {
        if (enemy == null)
        {
            return new List<LosPosition>();
        }

        List<LosPosition> possibleRays = rotateCheck(1);
        possibleRays.AddRange(rotateCheck(-1));

        if (HasClearShotFrom(transform.position))
        {
            possibleRays.Add(new LosPosition("", Ground(transform.position), 0f,
                FlatDistance(transform.position, enemy.transform.position),
                HitChanceFromPosition(transform.position) * VisibleFraction(transform.position, enemy.transform.position)));
        }

        List<LosPosition> nearby = possibleRays.FindAll(p => p.distance <= search.maxFireWalk);
        if (nearby.Count == 0 && possibleRays.Count > 0)
        {
            nearby = Thin(possibleRays, p => p.position, p => p.distance, search.minSpacing, 1);
        }

        possibleRays = Thin(nearby, p => p.position, p => p.distance, search.minSpacing, search.maxFireOptions);

        int n = 0;
        foreach (LosPosition possibleRay in possibleRays)
        {
            possibleRay.setId("firepos" + n++);
        }

        return possibleRays;
    }

    List<CoverPosition> FindViableCoverPositions()
    {
        if (enemy == null)
        {
            return new List<CoverPosition>();
        }

        Vector3 enemyPos = enemy.transform.position;
        Vector3 myGround = Ground(transform.position);
        List<CoverPosition> viablePositions = new List<CoverPosition>();

        foreach (Transform coverObjects in covers.transform)
        {
            foreach (Transform child in coverObjects)
            {
                if (!child.CompareTag("CoverPosition"))
                {
                    continue;
                }
                if (!NavMesh.SamplePosition(child.position, out NavMeshHit hit, search.navSnapDistance, NavMesh.AllAreas))
                {
                    continue;
                }

                Vector3 ground = hit.position;

                if (FlatDistance(ground, myGround) < search.standingRadius)
                {
                    continue;                      
                }
                if (!IsHiddenAt(ground))
                {
                    continue;                         
                }

                float walk = PathLength(ground);
                if (walk < 0f)
                {
                    continue;           
                }

                CoverPosition cover = new CoverPosition("", ground, walk, FlatDistance(ground, enemyPos));
                cover.distanceToFlag = FlagDistance(ground);
                viablePositions.Add(cover);
            }
        }

        viablePositions = Thin(viablePositions, c => c.position, c => c.distance, search.minSpacing, search.maxCoverOptions);

        int n = 0;
        foreach (CoverPosition coverPosition in viablePositions)
        {
            coverPosition.setId("coverpos" + n++);
        }

        return viablePositions;
    }

    bool IsAttacker => MatchManager.Instance != null && team == 0;

    bool MatchOver => MatchManager.Instance != null && MatchManager.Instance.IsOver;

    float FlagDistance(Vector3 position)
    {
        if (MatchManager.Instance == null)
        {
            return -1f;
        }
        return Mathf.Round(MatchManager.Instance.DistanceToFlag(position) * 10f) / 10f;
    }

    float CenterHeight => transform.localScale.y;


    float BodyHalfWidth => transform.localScale.x * 0.5f * 0.8f;

    Vector3 Ground(Vector3 center) => center - Vector3.up * CenterHeight;

    static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

    static float FlatDistance(Vector3 a, Vector3 b) => Vector3.Distance(Flat(a), Flat(b));


    float VisibleFraction(Vector3 from, Vector3 bodyCenter)
    {
        Vector3 side = Vector3.Cross(Vector3.up, Flat(bodyCenter - from).normalized) * BodyHalfWidth;
        Vector3 head = Vector3.up * CenterHeight * 0.6f;
        Vector3[] targets = { bodyCenter, bodyCenter + side, bodyCenter - side, bodyCenter + head };

        int open = 0;
        foreach (Vector3 t in targets)
        {
            if (!Physics.Linecast(from, t, layerMask))
            {
                open++;
            }
        }
        return open / (float)targets.Length;
    }

    bool HasClearShotFrom(Vector3 shooterCenter)
    {
        return VisibleFraction(shooterCenter, enemy.transform.position) >= search.minVisibleToShoot;
    }

    bool IsHiddenAt(Vector3 groundPos)
    {
        return VisibleFraction(enemy.transform.position, groundPos + Vector3.up * CenterHeight) <= search.maxVisibleInCover;
    }

    float PathLength(Vector3 groundTarget)
    {
        if (!NavMesh.SamplePosition(Ground(transform.position), out NavMeshHit start, search.navSnapDistance, NavMesh.AllAreas))
        {
            return -1f;
        }

        NavMeshPath path = new NavMeshPath();
        if (!NavMesh.CalculatePath(start.position, groundTarget, NavMesh.AllAreas, path) ||
            path.status != NavMeshPathStatus.PathComplete)
        {
            return -1f;
        }

        float length = 0f;
        for (int i = 1; i < path.corners.Length; i++)
        {
            length += Vector3.Distance(path.corners[i - 1], path.corners[i]);
        }
        return length;
    }

    static List<T> Thin<T>(List<T> items, Func<T, Vector3> getPos, Func<T, float> getWalk, float minSpacing, int max)
    {
        List<T> sorted = new List<T>(items);
        sorted.Sort((x, y) => getWalk(x).CompareTo(getWalk(y)));

        List<T> kept = new List<T>();
        foreach (T item in sorted)
        {
            bool tooClose = false;
            foreach (T k in kept)
            {
                if (Vector3.Distance(getPos(item), getPos(k)) < minSpacing)
                {
                    tooClose = true;
                    break;
                }
            }
            if (!tooClose)
            {
                kept.Add(item);
            }
            if (kept.Count >= max)
            {
                break;
            }
        }
        return kept;
    }

    float HitChanceFromPosition(Vector3 position)
    {
        if (enemy == null)
        {
            return 0;
        }

        float a = Mathf.Rad2Deg * Mathf.Atan(enemy.transform.localScale.x / 2 / (enemy.transform.position - position).magnitude);
        float b = Mathf.Rad2Deg * Mathf.Atan(enemy.transform.localScale.y / (enemy.transform.position - position).magnitude);

        if (a >= angleOfShot && b >= angleOfShot)
        {
            return 1f;
        }
        else if (a >= angleOfShot || b >= angleOfShot)
        {
            return Strip(Mathf.Min(a, b) / angleOfShot);
        }
        else
        {
            return Strip(a / angleOfShot) * Strip(b / angleOfShot);
        }

    }

    float Strip(float num)
    {
        return (2f / Mathf.PI) * (Mathf.Asin(num) + num * Mathf.Sqrt(1f - num * num));
    }


    IEnumerator SendState()
    {
        shouldSendState = false;
        lastSendTime = Time.time;
        stateSent = true;
        NPCState state = BuildState();

        string json = JsonUtility.ToJson(state);
        NPCResponse response = null;
        string outcome = "";
        float startTime = Time.realtimeSinceStartup;

        using (UnityWebRequest request = new UnityWebRequest("http://127.0.0.1:8000/decide", "POST"))
        {
            request.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(json));
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
            request.timeout = 15;

            yield return request.SendWebRequest();

            if (request.result == UnityWebRequest.Result.Success && !string.IsNullOrEmpty(request.downloadHandler.text))
            {
                try
                {
                    response = JsonUtility.FromJson<NPCResponse>(request.downloadHandler.text);
                }
                catch (System.Exception e)
                {
                    Debug.LogWarning("Couldn't read AI response: " + e.Message);
                    response = new NPCResponse(state.stateVersion, "HOLDOUT", 0);
                    outcome = "FAILED: unreadable reply -> ";
                }
            }
            else
            {
                Debug.LogWarning("AI request failed: " + request.error);
                response = new NPCResponse(state.stateVersion, "HOLDOUT", 0);
                outcome = "FAILED: " + request.error + " -> ";
            }
        }

        float latency = Time.realtimeSinceStartup - startTime;

        if (response.stateVersion == lastState.stateVersion)
        {
            outcome += ValidateAndPerform(response);
        }
        else
        {
            outcome += "IGNORED (stale, latest v" + lastState.stateVersion + ")";
        }

        DecisionLogger.Log(name, state, response, outcome, latency);

        if (state.stateVersion == lastState.stateVersion)
        {
            stateSent = false;
        }
    }

    IEnumerator MoveAndShoot(Vector3 chosen)
    {
        if (chosen == null)
        {
            exitAction();
            yield break;
        }

        Move(chosen);

        Debug.DrawLine(transform.position, chosen, Color.cyan, 5f);
        while (!HasArrived()) yield return null;

        for (int i = 0; i < 3; i++)
        {
            if (enemy == null)
            {
                exitAction();
                yield break;
            }
            if (ammo > 0)
            {
                RaycastHit hit;

                Vector3 aim = (enemy.transform.position - transform.position).normalized;
                Quaternion aimRotation = Quaternion.LookRotation(aim);
                Vector2 offset = Random.insideUnitCircle * 5f;
                Vector3 shotDirection = aimRotation * Quaternion.Euler(offset.y, offset.x, 0f) * Vector3.forward;

                Actioning enemyScript = enemy.GetComponent<Actioning>();
                enemyScript.increaseStress();

                if (Physics.Raycast(transform.position, shotDirection, out hit, 1000f, LayerMask.GetMask("Unit", "Cover")))
                {
                    if (hit.collider.gameObject.layer == LayerMask.NameToLayer("Unit"))
                    {
                        enemyScript.takeDamage(10);
                    }
                    BulletTracer tracerScript = Instantiate(tracer, transform.position, Quaternion.identity).GetComponent<BulletTracer>();
                    tracerScript.direction = shotDirection;
                    tracerScript.distance = hit.distance;
                }
                else
                {

                    BulletTracer tracerScript = Instantiate(tracer, transform.position, Quaternion.identity).GetComponent<BulletTracer>();
                    tracerScript.direction = shotDirection;
                    tracerScript.distance = 1000f;
                }
                ammo--;
                yield return new WaitForSeconds(1f);
            }

        }

        exitAction();
    }

    IEnumerator TakeCover(Vector3 chosen)
    {

        Move(chosen);

        while (!HasArrived()) yield return null;
        calmDown = true;
        exitAction();
    }

    IEnumerator Reload(int ammoNum)
    {
        calmDown = true;
        isReloading = true;
        for (int i = 0; i < ammoNum && ammo < maxAmmo; i++)
        {
            ammo++;
            yield return new WaitForSeconds(0.5f);
        }

        isReloading = false;
        exitAction();
    }

    IEnumerator Holdout()
    {
        calmDown = IsBehindCover();
        yield return new WaitForSeconds(2f);
        exitAction();
    }

    IEnumerator Capture()
    {
        MatchManager match = MatchManager.Instance;
        Vector3 target = match.FlagPosition;
        if (NavMesh.SamplePosition(target, out NavMeshHit hit, match.CaptureRadius, NavMesh.AllAreas))
        {
            target = hit.position;
        }

        Move(target);
        while (!HasArrived() && match.DistanceToFlag(transform.position) > match.CaptureRadius * 0.6f)
        {
            yield return null;
        }
        agent.ResetPath();

        yield return new WaitForSeconds(3f);
        exitAction();
    }

    void enterAction(String actionName, IEnumerator routine)
    {
        if (currentCoroutine != null)
        {
            StopCoroutine(currentCoroutine);
            isReloading = false;
            agent.ResetPath();
        }

        calmDown = false;
        currentAction = actionName;
        actionFree = false;
        currentCoroutine = StartCoroutine(routine);

    }

    void exitAction()
    {
        currentAction = "NONE";
        actionFree = true;
    }

    GUIStyle hudStyle;
    GUIStyle shadowStyle;

    void OnGUI()
    {
        if (!showHud) return;

        if (hudStyle == null)
        {
            hudStyle = new GUIStyle(GUI.skin.label) { fontSize = 28, fontStyle = FontStyle.Bold };
            shadowStyle = new GUIStyle(hudStyle);
            shadowStyle.normal.textColor = Color.black;
        }

        bool left = team == 0;
        hudStyle.alignment = left ? TextAnchor.UpperLeft : TextAnchor.UpperRight;
        shadowStyle.alignment = hudStyle.alignment;
        hudStyle.normal.textColor = GetBodyColor();

        string text = $"{name}\n{currentAction}\nHP {health:0}\nStress {stress:0.00}";

        float width = 400f, height = 160f, margin = 20f;
        Rect rect = left
            ? new Rect(margin, margin, width, height)
            : new Rect(Screen.width - width - margin, margin, width, height);

        GUI.Label(new Rect(rect.x + 2, rect.y + 2, rect.width, rect.height), text, shadowStyle);
        GUI.Label(rect, text, hudStyle);
    }

    Color GetBodyColor()
    {
        Material mat = GetComponent<Renderer>().sharedMaterial;
        if (mat.HasProperty("_BaseColor")) return mat.GetColor("_BaseColor");  
        if (mat.HasProperty("_Color")) return mat.color;                 
        return Color.white;
    }

    void takeDamage(int damage)
    {
        health -= damage;
        Debug.Log(health + " " + team);
        if (health <= 0)
        {
            Destroy(this.gameObject, 0.2f);
        }
        if (health <= 30)
        {
            healthCapReached = true;
        }
    }

    void increaseStress()
    {
        calmDown = false;
        stressModifier *= stressGrowth;
        stress += baseStressIncrease * stressModifier;
        stress = Mathf.Clamp01(stress);
        if (stress >= stressCap)
        {
            stressCapReached = true;
        }
    }

    void decreaseStress()
    {
        if (stressModifier < baseStressModifier)
        {
            stressModifier = baseStressModifier;
        }
        else if (stressModifier > baseStressModifier)
        {
            stressModifier -= stressReduction * Time.deltaTime;
        }

        stress -= baseStressDecrease * Time.deltaTime;
        stress = Mathf.Clamp01(stress);
        if (stress < stressCap)
        {
            stressCapUsed = false;
            stressCapReached = false;
        }
    }
}

[System.Serializable]
public class NPCState
{
    public int npcTeam;
    public int stateVersion;
    public float timeTillLastState;

    public String currentAction;

    public bool isEnemyBehindCover;
    public bool isEnemyReloading;
    public bool isBehindCover;

    public float distanceFromEnemy;
    public float distanceFromEnemyChange;

    public int ammo;
    public int maxAmmo;
    public float health;
    public float healthChange;
    public float enemyHealth;
    public float stress;
    public float stressChange;

    public float timeToReloadFull;

    public List<LosPosition> viableLosPositions;
    public List<CoverPosition> viableCoverPositions;

    public List<String> legalActions;

    public String role;
    public float timeLeft;
    public float captureProgress;
    public float captureTime;
    public float myDistanceToFlag;
    public float enemyDistanceToFlag;
    public bool enemyOnFlag;
    public bool meOnFlag;


}

[System.Serializable]
public class LosPosition
{
    public String id;
    [System.NonSerialized]
    public Vector3 position;
    public float distance;
    public float distanceFromEnemy;
    public float hitRateChance;

    public LosPosition(String id, Vector3 position, float distance, float distanceFromEnemy, float HitRateChance)
    {
        this.id = id;
        this.position = position;
        this.distance = distance;
        this.distanceFromEnemy = distanceFromEnemy;
        this.hitRateChance = HitRateChance;
    }

    public Vector3 getPosition()
    {
        return position;
    }

    public void setId(String id)
    {
        this.id = id;
    }
}

[System.Serializable]
public class CoverPosition
{
    public String id;
    [System.NonSerialized]
    public Vector3 position;
    public float distance;
    public float distanceFromEnemy;
    public float distanceToFlag = -1f;

    public CoverPosition(String id, Vector3 position, float distance, float distanceFromEnemy)
    {
        this.id = id;
        this.position = position;
        this.distance = distance;
        this.distanceFromEnemy = distanceFromEnemy;
    }

    public Vector3 getPosition()
    {
        return this.position;
    }

    public void setId(String id)
    {
        this.id = id;
    }
}

[System.Serializable]
public class NPCResponse
{
    public int stateVersion;
    public String choice;
    public int choiceID;
    public String reason;
    public List<String> toolsCalled;

    public NPCResponse(int stateVersion, String choice, int choiceID)
    {
        this.stateVersion = stateVersion;
        this.choice = choice;
        this.choiceID = choiceID;
    }

    public NPCResponse()
    {

    }
}

[System.Serializable]
public class PositionSettings
{
    [Header("Firing search")]
    public int maxSweepAngle = 40;   
    public int angleSkip = 8;     
    public int maxPerSide = 3;
    public float maxFireWalk = 25f;   
    public float minEndDistance = 8f;  

    [Header("Both lists")]
    public float minSpacing = 3f;   
    public int maxFireOptions = 4;
    public int maxCoverOptions = 6;
    public float standingRadius = 3f;   
    public float navSnapDistance = 3f;

    [Header("Body checks (4 rays: centre, both shoulders, head)")]
    [Range(0f, 1f)] public float minVisibleToShoot = 0.75f; 
    [Range(0f, 1f)] public float maxVisibleInCover = 0f;  

    public bool drawDebug = true;
}