using System;
using System.IO;
using System.Text;
using UnityEngine;
public static class DecisionLogger
{
    static string filePath;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetForNewPlaySession()
    {
        filePath = null;
    }

    static string FilePath
    {
        get
        {
            if (filePath == null)
            {
                string folder = Path.Combine(Application.dataPath, "..", "Logs", "Decisions");
                Directory.CreateDirectory(folder);
                filePath = Path.Combine(folder, $"decisions_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.txt");
            }
            return filePath;
        }
    }

    public static void Log(string npcName, NPCState s, NPCResponse r, string outcome, float latencySeconds)
    {
        var sb = new StringBuilder();

        sb.AppendLine("==================================================================");
        sb.AppendLine($" {npcName}   v{s.stateVersion}   game time {Time.time:F1}s   latency {latencySeconds:F2}s");
        sb.AppendLine("==================================================================");

        sb.AppendLine(" STATE");
        sb.AppendLine($"   Health        {s.health,6:F0}  ({Signed(s.healthChange)})     Enemy health  {s.enemyHealth:F0}");
        sb.AppendLine($"   Ammo          {s.ammo,6}/{s.maxAmmo}    Reload to full {s.timeToReloadFull:F1}s");
        sb.AppendLine($"   Stress        {s.stress,6:F2}  ({Signed(s.stressChange)})");
        sb.AppendLine($"   Enemy dist    {s.distanceFromEnemy,6:F1}  ({Signed(s.distanceFromEnemyChange)})");
        sb.AppendLine($"   Me in cover   {YesNo(s.isBehindCover),6}       Enemy in cover {YesNo(s.isEnemyBehindCover)}   Enemy reloading {YesNo(s.isEnemyReloading)}");
        sb.AppendLine($"   Current       {s.currentAction}      Time since last state {s.timeTillLastState:F1}s");
        if (!string.IsNullOrEmpty(s.role))
        {
            sb.AppendLine($"   Objective     {s.role}   time left {s.timeLeft:F0}s   capture {s.captureProgress:F1}/{s.captureTime:F0}s");
            sb.AppendLine($"   Flag dist     me {s.myDistanceToFlag:F1}{(s.meOnFlag ? " (ON FLAG)" : "")}   enemy {s.enemyDistanceToFlag:F1}{(s.enemyOnFlag ? " (ON FLAG)" : "")}");
        }
        sb.AppendLine();

        sb.AppendLine(" FIRING POSITIONS");
        if (s.viableLosPositions == null || s.viableLosPositions.Count == 0)
        {
            sb.AppendLine("   (none)");
        }
        else
        {
            sb.AppendLine("   id           walk    to enemy   hit chance");
            foreach (LosPosition p in s.viableLosPositions)
                sb.AppendLine($"   {p.id,-11} {p.distance,6:F1}    {p.distanceFromEnemy,6:F1}      {p.hitRateChance * 100f,5:F0}%");
        }
        sb.AppendLine();

        sb.AppendLine(" COVER POSITIONS");
        if (s.viableCoverPositions == null || s.viableCoverPositions.Count == 0)
        {
            sb.AppendLine("   (none)");
        }
        else
        {
            sb.AppendLine("   id           walk    to enemy   to flag");
            foreach (CoverPosition p in s.viableCoverPositions)
                sb.AppendLine($"   {p.id,-11} {p.distance,6:F1}    {p.distanceFromEnemy,6:F1}    {p.distanceToFlag,6:F1}");
        }
        sb.AppendLine();

        sb.AppendLine($" LEGAL      {(s.legalActions == null ? "(none)" : string.Join(", ", s.legalActions))}");
        sb.AppendLine();

        sb.AppendLine(" AI ANSWER");
        if (r == null)
        {
            sb.AppendLine("   (no response)");
        }
        else
        {
            sb.AppendLine($"   Choice     {r.choice}   id {r.choiceID}   (answered v{r.stateVersion})");
            sb.AppendLine($"   Reason     {(string.IsNullOrEmpty(r.reason) ? "-" : r.reason)}");
            sb.AppendLine($"   Tools      {(r.toolsCalled == null || r.toolsCalled.Count == 0 ? "-" : string.Join(", ", r.toolsCalled))}");
        }
        sb.AppendLine($"   Outcome    {outcome}");
        sb.AppendLine();

        File.AppendAllText(FilePath, sb.ToString());
    }

    static string Signed(float v) => v >= 0 ? $"+{v:F1}" : $"{v:F1}";
    static string YesNo(bool b) => b ? "yes" : "no";
}