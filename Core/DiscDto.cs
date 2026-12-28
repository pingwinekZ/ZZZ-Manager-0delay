using System.Text.Json.Serialization;

namespace ZZZManager.Core;

/// <summary>
/// Wire DTOs for the website's local HTTP API. Field names mirror
/// <c>app/src/discManager/types.ts</c> in the zenless-optimizer repo.
/// </summary>
public sealed class DiscSubstatDto
{
    /// <summary>Substat key, e.g. <c>crit_dmg_</c>.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Number of rolls on this substat (base roll included). Compared for exact equality when given.</summary>
    public int? Upgrades { get; set; }

    /// <summary>Optional displayed value (fractions for percentages). Checked with a +/-0.15 tolerance when given.</summary>
    public double? Value { get; set; }
}

public sealed class DiscDto
{
    /// <summary>Correlation id, unique per job, echoed back in <c>results[].id</c>.</summary>
    public string? Id { get; set; }

    public string SetKey { get; set; } = string.Empty;
    public string SlotKey { get; set; } = string.Empty;
    public string Rarity { get; set; } = string.Empty;
    public int Level { get; set; }
    public string MainStatKey { get; set; } = string.Empty;
    public List<DiscSubstatDto>? Substats { get; set; }

    /// <summary>Owner character key; empty/absent means unequipped.</summary>
    public string? Location { get; set; }

    public bool? Lock { get; set; }
}

public sealed class LockRequest
{
    public List<DiscDto>? Lock { get; set; }
    public List<DiscDto>? Unlock { get; set; }

    /// <summary>
    /// Optional merged triage list: discs to mark as discarded in the same job and scan as the
    /// lock/unlock instructions. A disc that is locked in game is unlocked first, then marked.
    /// </summary>
    public List<DiscDto>? Dismantle { get; set; }

    /// <summary>Optional extra list: clear the discard mark in the same job and scan.</summary>
    public List<DiscDto>? Unmark { get; set; }

    /// <summary>Optional: marks this job as part of a min-max run and holds the job indicator between jobs.</summary>
    public bool? MinMax { get; set; }
}

public sealed class DismantleRequest
{
    public List<DiscDto>? Dismantle { get; set; }

    /// <summary>Optional extra list accepted by the manager for clearing a discard mark (the site never sends it).</summary>
    public List<DiscDto>? Unmark { get; set; }

    /// <summary>Optional: marks this job as part of a min-max run and holds the job indicator between jobs.</summary>
    public bool? MinMax { get; set; }
}

/// <summary>
/// Request for <c>POST /dismantle-discarded</c>: dismantles every Drive Disc that is currently
/// marked as discarded. The game flow uses Quick Select -> Select all discarded -> Confirm ->
/// Dismantle -> Confirm -> Obtained Confirm, so no disc list is needed.
/// </summary>
public sealed class DismantleDiscardedRequest
{
    /// <summary>Optional correlation id for the job's single instruction; echoed in <c>results[].id</c>. Defaults to <c>dismantle-discarded</c>.</summary>
    public string? Id { get; set; }

    /// <summary>Optional: marks this job as part of a min-max run and holds the job indicator between jobs.</summary>
    public bool? MinMax { get; set; }
}

public sealed class EquipInstruction
{
    public DiscDto? Disc { get; set; }

    /// <summary>Target agent key, or empty to unequip.</summary>
    public string? Location { get; set; }
}

public sealed class EquipRequest
{
    public List<EquipInstruction>? Equip { get; set; }

    /// <summary>Optional: marks this job as part of a min-max run and holds the job indicator between jobs.</summary>
    public bool? MinMax { get; set; }
}

/// <summary>One Drive Disc Customization (tuning) instruction for <c>POST /tune</c>.</summary>
public sealed class TuneInstruction
{
    /// <summary>Correlation id, unique per job, echoed back in <c>results[].id</c>.</summary>
    public string? Id { get; set; }

    /// <summary>Catalog set key, e.g. <c>BunnyInWonderland</c>.</summary>
    public string SetKey { get; set; } = string.Empty;

    /// <summary>Partition "1".."6", or empty / "random" for a random partition.</summary>
    public string? SlotKey { get; set; }

    /// <summary>Optional main stat key. Partitions 4-6: empty = random main stat; set = main stat orientation (Tune x01 only). Partitions 1-3: fixed single main stat (HP / ATK / DEF); empty or that key only.</summary>
    public string MainStatKey { get; set; } = string.Empty;

    /// <summary>Optional substat keys (0-2); the Stats Selection screen allows up to two.</summary>
    public List<string>? Substats { get; set; }

    /// <summary>Tune amount: 1 (Tune x01) or 10 (Tune x10). Default 1.</summary>
    public int Count { get; set; } = 1;

    /// <summary>Button to press on the Tuning Results screen: "return" (default) or "again".</summary>
    public string? After { get; set; } = "return";
}

public sealed class TuneRequest
{
    public List<TuneInstruction>? Tune { get; set; }

    /// <summary>Optional: marks this job as part of a min-max run and holds the job indicator between jobs.</summary>
    public bool? MinMax { get; set; }
}

/// <summary>
/// One Drive Disc upgrade (Enhance) instruction for <c>POST /upgrade</c>. Any disc of the slot
/// can be upgraded (equipped or not); the agent screen identified by <see cref="Location"/> (or
/// <see cref="DiscDto.Location"/>) is opened to reach the slot list.
/// </summary>
public sealed class UpgradeInstruction
{
    public DiscDto? Disc { get; set; }

    /// <summary>Agent key whose Equipment screen is opened to reach the slot list. Empty falls back to <c>disc.location</c>.</summary>
    public string? Location { get; set; }

    /// <summary>
    /// Target level: a stage level of the rarity (multiples of 3: 3, 6, 9, 12, 15). Empty or 0
    /// means the maximum level for the disc rarity (S = 15, A = 12, B = 9).
    /// </summary>
    public int? TargetLevel { get; set; }
}

public sealed class UpgradeRequest
{
    public List<UpgradeInstruction>? Upgrade { get; set; }

    /// <summary>Optional: marks this job as part of a min-max run and holds the job indicator between jobs.</summary>
    public bool? MinMax { get; set; }
}

/// <summary>
/// Request for <c>POST /minmax</c>: starts or releases the min-max indicator hold. While held, the
/// job indicator stays visible between jobs (with a lease refreshed by min-max jobs).
/// </summary>
public sealed class MinMaxRequest
{
    public bool? Active { get; set; }
}

public sealed class MinMaxStateResponse
{
    public bool Active { get; set; }
}

public sealed class ErrorResponse
{
    public string Error { get; set; } = string.Empty;

    public ErrorResponse()
    {
    }

    public ErrorResponse(string error)
    {
        Error = error;
    }
}
