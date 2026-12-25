using System.Drawing;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using ZZZManager.Core;

namespace ZZZManager.Scanning;

public sealed class ScanProfileFile
{
    public string Version { get; set; } = "";
    public string? Description { get; set; }
    public List<ScanProfile> Profiles { get; set; } = new();

    public static ScanProfileFile Load()
    {
        return JsonSerializer.Deserialize<ScanProfileFile>(
            File.ReadAllText(AppPaths.DataFile("scan_profiles.json")), JsonDefaults.Read)
            ?? throw new InvalidDataException("Cannot load scan_profiles.json.");
    }

    public ScanProfile? Find(string profileName)
    {
        return Profiles.FirstOrDefault(
            profile => string.Equals(profile.Name, profileName, StringComparison.OrdinalIgnoreCase));
    }

    public ScanProfile ResolveRequired(string profileName)
    {
        if (Profiles.Count == 0)
        {
            throw new InvalidDataException("scan_profiles.json does not contain any profiles.");
        }

        return Find(profileName)
            ?? throw new ArgumentException(
                $"Unknown scan profile: {profileName}. Available profiles: {string.Join(", ", Profiles.Select(profile => profile.Name))}.",
                nameof(profileName));
    }
}

public sealed class ScanProfile
{
    public string Name { get; set; } = "";
    public string TraversalMode { get; set; } = "SafeBandViewport";
    public string RowAdvanceMode { get; set; } = "WheelVerified";
    public string SelectionAnchorMode { get; set; } = "";
    public int[] StandardScreen { get; set; } = [1920, 1080];
    public int VisibleRows { get; set; } = 4;
    public int VisibleColumns { get; set; } = 9;
    public int WaitForBackpackSeconds { get; set; } = 10;
    public int ClickDelayMs { get; set; } = 90;
    public int LoadTimeoutMs { get; set; } = 1200;
    public int LoadPollMs { get; set; } = 50;
    public int PanelSettleDelayMs { get; set; } = 90;
    public int MinPanelSettleDelayMs { get; set; } = 40;
    public int PanelChangedMinimumAcceptMs { get; set; } = 120;
    public int PanelUnchangedFallbackMs { get; set; } = 180;
    public int MinPanelUnchangedFallbackMs { get; set; } = 80;
    public int PostKeyPressDelayMs { get; set; } = 50;
    public int ListStableTimeoutMs { get; set; } = 500;
    public int MinListStableTimeoutMs { get; set; } = 180;
    public int MinScrollTickDelayMs { get; set; } = 40;
    public int ListStableConfirmFrames { get; set; } = 1;
    public int WheelDelayMs { get; set; } = 420;
    public int ScrollWheelDelta { get; set; } = -120;
    public int ScrollTickDelta { get; set; } = -120;
    public int ScrollTickDelayMs { get; set; } = 80;
    public bool AllowScrollRecovery { get; set; } = false;
    public int ScrollMaxTicksPerRow { get; set; } = 25;
    public int CalibrationRows { get; set; } = 5;
    public int DuplicateRowThreshold { get; set; } = 9;
    public int ResetToTopWheelTicks { get; set; } = 45;
    public int ResetToTopWheelDelayMs { get; set; } = 6;
    public int ColorTolerance { get; set; } = 26;
    public VisualProbeOptions VisualProbes { get; set; } = new();
    public Dictionary<string, int[]> Points { get; set; } = new();
    public Dictionary<string, int[]> Colors { get; set; } = new();
    public Dictionary<string, int[]> Rectangles { get; set; } = new();

    /// <summary>
    /// Optional dynamic row anchoring (see <see cref="RowAnchorLayout"/>). Null keeps the
    /// rectangles fixed (warehouse profile); the agent Equipment preview enables it because the
    /// stats block shifts down with a two-line disc title.
    /// </summary>
    public RowAnchorLayout? RowAnchor { get; set; }

    /// <summary>
    /// In-game Drive Disc filter controls for this screen (warehouse storage or agent slot list)
    /// plus the shared Filter Sets dialog.
    /// </summary>
    public DriveDiscFilterLayout? Filter { get; set; }

    /// <summary>In-game Drive Disc Customization (tuning) screens: main, Track Settings dialog, stats selection and results.</summary>
    public TuneLayout? Tune { get; set; }

    /// <summary>Agent equipment slot list Enhance button and the disc upgrade (Enhance) menu geometry.</summary>
    public UpgradeLayout? Upgrade { get; set; }

    /// <summary>Dismantle Drive Discs screens and the two entry buttons (warehouse and Drive Disc creation menu).</summary>
    public DismantleLayout? Dismantle { get; set; }

    public PointF Point(string key)
    {
        var point = Points[key];
        return new PointF(point[0] / (float)StandardScreen[0], point[1] / (float)StandardScreen[1]);
    }

    public RectangleF Rectangle(string key)
    {
        var rect = Rectangles[key];
        var x = rect[0] / (float)StandardScreen[0];
        var y = rect[1] / (float)StandardScreen[1];
        var width = (rect[2] - rect[0]) / (float)StandardScreen[0];
        var height = (rect[3] - rect[1]) / (float)StandardScreen[1];
        return new RectangleF(x, y, width, height);
    }

    public bool HasRectangle(string key)
    {
        return Rectangles.ContainsKey(key);
    }

    public Color Color(string key)
    {
        return ColorMath.FromArgbArray(Colors[key]);
    }

    public string? MatchRarity(Color color)
    {
        if (color.IsCloseTo(Color("rarityS"), ColorTolerance))
        {
            return "S";
        }

        if (color.IsCloseTo(Color("rarityA"), ColorTolerance))
        {
            return "A";
        }

        if (color.IsCloseTo(Color("rarityB"), ColorTolerance))
        {
            return "B";
        }

        return null;
    }

    public IReadOnlyList<string> OrderedRoiKeys()
    {
        var known = new[]
        {
            "name",
            "level",
            "mainStat",
            "mainStatValue",
            "subStat1",
            "subStatValue1",
            "subStat2",
            "subStatValue2",
            "subStat3",
            "subStatValue3",
            "subStat4",
            "subStatValue4"
        };
        var extra = Rectangles
            .Keys
            .Where(key => !known.Contains(key))
            .ToArray();
        return known.Concat(extra).ToList();
    }
}

/// <summary>
/// Dynamic row anchoring for preview panels whose content shifts vertically with the number of
/// title lines (the agent Equipment tab preview). The anchor row (the dark level pill) is located
/// inside a vertical search band; every ordered preview rectangle except the title is shifted by
/// the measured offset relative to the seed layout, and the title lines are laid out between the
/// fixed title top and <see cref="TitleLevelGap"/> above the detected anchor row.
/// </summary>
public sealed class RowAnchorLayout
{
    /// <summary>"levelPill" enables anchoring; empty or any other value keeps rectangles fixed.</summary>
    public string Mode { get; set; } = "";

    /// <summary>Rectangle key of the anchor row (default: the level pill).</summary>
    public string AnchorKey { get; set; } = "level";

    /// <summary>Rectangle key of the multi-line title (default: name).</summary>
    public string TitleKey { get; set; } = "name";

    /// <summary>Top of the anchor pill in the seed layout (the two-line title capture).</summary>
    public int SeedAnchorTop { get; set; }

    public int SearchTop { get; set; }
    public int SearchBottom { get; set; }
    public int ProbeX1 { get; set; }
    public int ProbeX2 { get; set; }
    public int DarkThreshold { get; set; } = 12;
    public double MinimumDarkFraction { get; set; } = 0.55;
    public int MinimumRunHeight { get; set; } = 24;
    public int TitleLevelGap { get; set; } = 16;
    public int TitleLinePitch { get; set; } = 33;
    public int SeedTitleLines { get; set; } = 2;
    public int MaximumTitleLines { get; set; } = 3;

    /// <summary>Split rectangles that contain two or more stacked text lines (wrapped name/labels) into one OCR region per line.</summary>
    public bool SplitWrappedLines { get; set; } = true;

    [JsonIgnore]
    public bool IsEnabled => string.Equals(Mode, "levelPill", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Layout of the in-game Drive Disc filter UI in 1920x1080 client coordinates. Every context has
/// one drawer (warehouse or agent slot list); both open the same Filter Sets dialog. The warehouse
/// drawer is reset before partitions are selected, so <see cref="DriveDiscFilterDrawerLayout.PartitionPoints"/>
/// are measured in the reset (no selected-set rows) layout. Selected-set rows push the lower
/// sections down, which is why partitions must be enabled before sets.
/// </summary>
public sealed class DriveDiscFilterLayout
{
    public FilterSetDialogLayout SetDialog { get; set; } = new();
    public DriveDiscFilterDrawerLayout Drawer { get; set; } = new();

    /// <summary>Maximum sets selected in one Filter Sets dialog session; larger batches are split.</summary>
    public int MaxSelectedSets { get; set; } = 4;
}

public sealed class DriveDiscFilterDrawerLayout
{
    /// <summary>Click target that opens/closes the drawer (warehouse funnel button or agent Filter pill).</summary>
    public int[] OpenPoint { get; set; } = [];

    /// <summary>Rectangle around the filter icon; it turns saturated blue when any filter is active.</summary>
    public int[] ActiveProbeRect { get; set; } = [];

    /// <summary>Right-hand drawer area, used to detect that the drawer is open.</summary>
    public int[] DrawerRect { get; set; } = [];

    /// <summary>"Drive Disc Filter" title rectangle used as the drawer-open OCR/probe region.</summary>
    public int[] HeaderRect { get; set; } = [];

    public int[] ClosePoint { get; set; } = [];
    public int[] ResetPoint { get; set; } = [];
    public int[] SetSelectPoint { get; set; } = [];

    /// <summary>Bounds of the first blue selected-set row under the Set button (y1..y2).</summary>
    public int[] SetSelectedRowsRect { get; set; } = [];

    /// <summary>Partition 1..6 button centers in the reset drawer layout. Empty for the agent drawer.</summary>
    public List<int[]> PartitionPoints { get; set; } = new();

    /// <summary>Blue of the filter button circle when any filter is active (A,R,G,B).</summary>
    public int[] ActiveColor { get; set; } = [255, 0, 139, 255];

    /// <summary>Blue of a selected partition / set row button (A,R,G,B).</summary>
    public int[] SelectedColor { get; set; } = [255, 0, 139, 255];

    /// <summary>Vertical pitch of stacked selected-set rows under Set / Select.</summary>
    public int SelectedRowPitch { get; set; } = 58;
}

public sealed class FilterSetDialogLayout
{
    public int[] Rect { get; set; } = [];
    public int[] ClosePoint { get; set; } = [];
    public int[] ResetPoint { get; set; } = [];
    public int[] ConfirmPoint { get; set; } = [];

    /// <summary>Visible 4x3 tile grid (no scrollbar; mouse wheel scrolls the 8x4 set list).</summary>
    public int[] GridRect { get; set; } = [];

    /// <summary>Center of the first visible tile in the top-left grid position.</summary>
    public int[] FirstCellCenter { get; set; } = [];

    public int Columns { get; set; }
    public int VisibleRows { get; set; }
    public int TotalRows { get; set; }
    public int CellWidth { get; set; }
    public int CellHeight { get; set; }
    public int ColumnPitch { get; set; }
    public int RowPitch { get; set; }

    /// <summary>Set-name OCR rectangle relative to the tile's top-left corner.</summary>
    public int[] NameRectOffset { get; set; } = [];

    /// <summary>Yellow selection-check rectangle relative to the tile's top-left corner (may extend past the right edge).</summary>
    public int[] SelectedMarkRectOffset { get; set; } = [];

    /// <summary>Yellow of the selected-set check mark on a tile (A,R,G,B).</summary>
    public int[] SelectedMarkColor { get; set; } = [255, 254, 222, 0];
}

/// <summary>
/// Layout of the in-game Drive Disc Customization (tuning) flow in 1920x1080 client coordinates:
/// the top-bar entry button on the agent Equipment slot list, the customization main screen,
/// the Track Settings dialog, the Stats Selection screen and the Tuning Results / animation screens.
/// </summary>
public sealed class TuneLayout
{
    /// <summary>Click point of the top-bar "Drive Disc Customization" button on the agent slot list.</summary>
    public int[] CustomizationButton { get; set; } = [];

    /// <summary>OCR rectangle of the customization title ("Press the number to select a Drive Disc partition").</summary>
    public int[] MainTitle { get; set; } = [];

    /// <summary>OCR rectangle of the partition description line (contains "random" while random is selected).</summary>
    public int[] PartitionDescription { get; set; } = [];

    /// <summary>OCR rectangle of the current orientation set name card on the main screen.</summary>
    public int[] SetName { get; set; } = [];

    public int[] OrientationButton { get; set; } = [];
    public int[] TrackSettingsButton { get; set; } = [];
    public int[] TuneButton01 { get; set; } = [];
    public int[] TuneButton10 { get; set; } = [];

    /// <summary>OCR rectangle of the rightmost top-bar balance (the tuning currency spent by Tune x01/x10).</summary>
    public int[] CurrencyBalanceRect { get; set; } = [];

    /// <summary>OCR rectangle of the cost number shown on the Tune x01 button.</summary>
    public int[] TuneCost01Rect { get; set; } = [];

    /// <summary>OCR rectangle of the cost number shown on the Tune x10 button.</summary>
    public int[] TuneCost10Rect { get; set; } = [];

    /// <summary>Click points of partition slots 1..6 on the wheel.</summary>
    public List<int[]> SlotPoints { get; set; } = new();

    public TuneTrackDialogLayout TrackDialog { get; set; } = new();
    public TuneStatsLayout Stats { get; set; } = new();
    public TuneResultsLayout Results { get; set; } = new();
    public TuneConfirmLayout Confirm { get; set; } = new();
}

public sealed class TuneTrackDialogLayout
{
    public int[] Title { get; set; } = [];
    public int[] ClosePoint { get; set; } = [];

    /// <summary>Bottom button label rectangle: reads "Cancel" or "Replace". Its center is the click point.</summary>
    public int[] ConfirmRect { get; set; } = [];

    public int[] GridRect { get; set; } = [];
    public int[] GridCenter { get; set; } = [];
    public int[] FirstCellCenter { get; set; } = [];
    public int Columns { get; set; } = 4;
    public int VisibleRows { get; set; } = 2;
    public int CellWidth { get; set; } = 162;
    public int CellHeight { get; set; } = 152;
    public int ColumnPitch { get; set; } = 177;
    public int RowPitch { get; set; } = 170;

    /// <summary>Set-name OCR rectangle relative to the tile's top-left corner.</summary>
    public int[] NameRectOffset { get; set; } = [];
}

public sealed class TuneStatsLayout
{
    public int[] Title { get; set; } = [];
    public int[] CurrentSet { get; set; } = [];

    /// <summary>Top-left cell center of the 2-column main-stat button grid.</summary>
    public int[] MainFirstCellCenter { get; set; } = [];
    public int MainColumns { get; set; } = 2;
    public int MainRows { get; set; } = 5;
    public int MainCellWidth { get; set; } = 274;
    public int MainCellHeight { get; set; } = 54;
    public int MainColumnPitch { get; set; } = 298;
    public int MainRowPitch { get; set; } = 82;

    /// <summary>Top-left cell center of the 2-column sub-stat button grid.</summary>
    public int[] SubFirstCellCenter { get; set; } = [];
    public int SubColumns { get; set; } = 2;
    public int SubRows { get; set; } = 5;
    public int SubCellWidth { get; set; } = 270;
    public int SubCellHeight { get; set; } = 52;
    public int SubColumnPitch { get; set; } = 297;
    public int SubRowPitch { get; set; } = 82;

    public int[] SubstatCountRect { get; set; } = [];
    public int[] ConfirmRect { get; set; } = [];
    public int[] ConfirmPoint { get; set; } = [];
    public int[] CancelPoint { get; set; } = [];
}

/// <summary>
/// Confirmation prompt shown when Tune is pressed with an oriented main stat ("Main Stat
/// Oriented: CRIT Rate" / "Consume the above materials ..." / Cancel + Confirm).
/// </summary>
public sealed class TuneConfirmLayout
{
    /// <summary>OCR rectangle of the "Main Stat Oriented: ..." title line.</summary>
    public int[] Title { get; set; } = [];

    /// <summary>Confirm button rectangle; its center is clicked.</summary>
    public int[] ConfirmButtonRect { get; set; } = [];

    /// <summary>Cancel button rectangle; its center is clicked when leaving the prompt.</summary>
    public int[] CancelButtonRect { get; set; } = [];
}

public sealed class TuneResultsLayout
{
    public int[] Title { get; set; } = [];

    /// <summary>OCR rectangle of the "Skip" button on the tuning animation screen; its center is clicked.</summary>
    public int[] SkipRect { get; set; } = [];

    /// <summary>Bottom-left repeat-tune button rectangle ("Tune Partition N x 01").</summary>
    public int[] RepeatButtonRect { get; set; } = [];

    /// <summary>Bottom-right Return button rectangle when the Tune Again button is present (selected partition result).</summary>
    public int[] ReturnButtonRect { get; set; } = [];

    /// <summary>Centered Return button rectangle when no Tune Again button is shown (random partition / Tune x10 result).</summary>
    public int[] ReturnCenteredButtonRect { get; set; } = [];
}

/// <summary>
/// Agent Equipment slot list Enhance button and the disc upgrade (Enhance) menu in 1920x1080 client
/// coordinates. All rectangles are standard-screen coordinates; button rectangles are clicked at
/// their center and their labels are OCR'd before the click.
/// </summary>
public sealed class UpgradeLayout
{
    /// <summary>Bottom-right Enhance button on the agent slot list (next to Replace).</summary>
    public int[] EnhanceButtonRect { get; set; } = [];

    /// <summary>Menu title ("&lt;set&gt; [slot]"), e.g. "Swing Jazz [6]".</summary>
    public int[] MenuTitleRect { get; set; } = [];

    /// <summary>Top-right red X close button.</summary>
    public int[] CloseButtonRect { get; set; } = [];

    /// <summary>Left progress-bar cell: current disc level.</summary>
    public int[] LevelRect { get; set; } = [];

    /// <summary>Middle progress-bar cell: "selected XP / next XP" or "MAX".</summary>
    public int[] XpRect { get; set; } = [];

    /// <summary>Right progress-bar cell: disc level after applying the added materials.</summary>
    public int[] PreviewLevelRect { get; set; } = [];

    /// <summary>Hint/status line: "Hold to add materials continuously", "Randomly boost N stat(s)" or the upgrade-limit message.</summary>
    public int[] StatusRect { get; set; } = [];

    /// <summary>"Add until next stage" button.</summary>
    public int[] AddButtonRect { get; set; } = [];

    /// <summary>"Upgrade" button.</summary>
    public int[] UpgradeButtonRect { get; set; } = [];

    /// <summary>OCR rectangles of the EXP material counters (selected/owned), left to right.</summary>
    public List<int[]> MaterialRects { get; set; } = new();

    /// <summary>OCR rectangle of the Credits counter (owned/required).</summary>
    public int[] CreditsRect { get; set; } = [];
}

/// <summary>
/// Layout of the Dismantle Drive Discs flow in 1920x1080 client coordinates: the entry buttons on
/// the Drive Disc Storage screen and on the Drive Disc customization (creation) screen, the
/// Dismantle Drive Discs screen, the Quick Select dialog, the S-Rank confirmation prompt and the
/// Obtained screen. Button rectangles are OCR'd before the click and clicked at their center.
/// </summary>
public sealed class DismantleLayout
{
    /// <summary>Bottom-left "Dismantle" button on Drive Disc Storage (warehouse).</summary>
    public int[] WarehouseDismantleButtonRect { get; set; } = [];

    /// <summary>Bottom-left "Dismantle" button on the Drive Disc customization (creation) screen.</summary>
    public int[] CreationDismantleButtonRect { get; set; } = [];

    /// <summary>Title "Dismantle Drive Discs N/300" (also shows the selected disc count).</summary>
    public int[] TitleRect { get; set; } = [];

    /// <summary>Bottom-left "Quick Select" / "Deselect" button on the Dismantle Drive Discs screen.</summary>
    public int[] QuickSelectButtonRect { get; set; } = [];

    /// <summary>Bottom-right "Dismantle" button on the Dismantle Drive Discs screen.</summary>
    public int[] DismantleButtonRect { get; set; } = [];

    /// <summary>"Quick Select" dialog title.</summary>
    public int[] QuickSelectTitleRect { get; set; } = [];

    /// <summary>"Select all discarded" button inside the Quick Select dialog; turns blue when selected.</summary>
    public int[] SelectAllDiscardedButtonRect { get; set; } = [];

    /// <summary>"Drive Discs that meet the above conditions: N" line inside the Quick Select dialog.</summary>
    public int[] ConditionCountRect { get; set; } = [];

    /// <summary>"Confirm" button inside the Quick Select dialog.</summary>
    public int[] QuickSelectConfirmButtonRect { get; set; } = [];

    /// <summary>Red X close button of the Quick Select dialog.</summary>
    public int[] QuickSelectCloseRect { get; set; } = [];

    /// <summary>Blue fraction of the "Select all discarded" button when it is selected.</summary>
    public double SelectedBlueThreshold { get; set; } = 0.30;

    /// <summary>Confirmation prompt line 1: "There are S-Rank Drive Discs among those selected.".</summary>
    public int[] ConfirmPromptLine1Rect { get; set; } = [];

    /// <summary>Confirmation prompt line 2: "Dismantle?".</summary>
    public int[] ConfirmPromptLine2Rect { get; set; } = [];

    /// <summary>"Confirm" button on the dismantle confirmation prompt.</summary>
    public int[] PromptConfirmButtonRect { get; set; } = [];

    /// <summary>"Obtained" screen title.</summary>
    public int[] ObtainedTitleRect { get; set; } = [];

    /// <summary>"Confirm" button on the Obtained screen.</summary>
    public int[] ObtainedConfirmButtonRect { get; set; } = [];
}

public sealed class VisualProbeOptions
{
    public SelectionAnchorPolicy SelectionAnchor { get; set; } = new();
    // Kept for backward-compatible profile deserialization. Warehouse readiness no longer uses a signal vote.
    public int RequiredSignals { get; set; } = 2;
    public int RequiredStableFrames { get; set; } = 2;
    public int PollMilliseconds { get; set; } = 250;
    public ChromaticProbePolicy BackpackReady { get; set; } = new();
    public WarehousePreflightPolicy WarehousePreflight { get; set; } = new();
    public RarityProbePolicy Rarity { get; set; } = new();
    public RowPresenceProbePolicy RowPresence { get; set; } = new();
}

public sealed class WarehousePreflightPolicy
{
    /// <summary>
    /// Expected English title text of the Drive Disc storage screen (as read by header OCR).
    /// Confirmed from calibration screenshots; an empty value fails closed.
    /// </summary>
    public string WarehouseTitle { get; set; } = "Drive Disc Storage";
    public int RequiredStableFrames { get; set; } = 2;
    public int PollMilliseconds { get; set; } = 250;
    public double ExactTitleMinimumConfidence { get; set; } = 0.55;
    public double FuzzyTitleMinimumConfidence { get; set; } = 0.75;
    public int MaximumTitleEditDistance { get; set; } = 1;
    public int GridMinimumScore { get; set; } = 70;
    public int LayoutMinimumScore { get; set; } = 70;
    public int CountConsensusFrames { get; set; } = 2;
    public int CountMaximumAttempts { get; set; } = 3;
    public int MinimumInventoryCapacity { get; set; } = 100;
    public int MaximumInventoryCapacity { get; set; } = 9999;
    public int MonitorPollMilliseconds { get; set; } = 150;
    public int MonitorFailureFrames { get; set; } = 2;
    public int MonitorMaximumAgeMilliseconds { get; set; } = 300;
    public int MonitorMinimumScore { get; set; } = 70;
}

public sealed class ChromaticProbePolicy
{
    public int Radius { get; set; } = 24;
    public int HueToleranceDegrees { get; set; } = 35;
    public double MinimumSaturation { get; set; } = 0.45;
    public double MinimumValue { get; set; } = 0.30;
    public double MinimumCoverage { get; set; } = 0.12;
}

public sealed class RarityProbePolicy
{
    public int MaximumScore { get; set; } = 42;
    public int MinimumCandidateMargin { get; set; } = 8;
}

public sealed class RowPresenceProbePolicy
{
    public int PatchRadius { get; set; } = 3;
    public int MinimumLuminanceTolerance { get; set; } = 18;
    public double RelativeLuminanceTolerance { get; set; } = 0.35;
    public int EdgeThreshold { get; set; } = 18;
    public double MinimumEdgeDensity { get; set; } = 0.003;
}
