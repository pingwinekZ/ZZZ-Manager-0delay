namespace ZZZManager.Calibration;

public sealed record CalibrationShot(string Id, string Title, string Group, bool Required, string Instructions);

/// <summary>
/// The 1920×1080 English screenshot set needed to calibrate the layout profile, OCR regions and
/// key hints before any input is sent to the live game (see PLAN.md, M0 and section 6).
/// </summary>
public static class CalibrationChecklist
{
    public const string WarehouseGroup = "Warehouse (Drive Disc storage)";
    public const string WarehouseFilterGroup = "Warehouse filter";
    public const string KeysGroup = "Key hints";
    public const string AgentGroup = "Agent details";
    public const string AgentFilterGroup = "Agent filter";
    public const string FilterSetsGroup = "Filter Sets dialog";
    public const string ExtraGroup = "Optional extras";

    public static readonly IReadOnlyList<CalibrationShot> Shots =
    [
        new("warehouse_selected_unlocked",
            "Storage + selected disc (unlocked, not discarded)",
            WarehouseGroup,
            Required: true,
            "Open the Drive Disc Storage screen and select a disc that is NOT locked and NOT marked as discarded, " +
            "so the detail panel, the lock / discard icons and the bottom-right key hints ('R Discard', 'T Lock') " +
            "are all clearly visible."),
        new("warehouse_selected_locked",
            "Storage + selected disc (locked)",
            WarehouseGroup,
            Required: true,
            "Same storage screen, with a LOCKED disc selected (lock badge on the tile, bottom-right hint shows " +
            "'T Unlock'). Not marked as discarded."),
        new("warehouse_selected_discarded",
            "Storage + selected disc (marked as discarded)",
            WarehouseGroup,
            Required: true,
            "Same storage screen, with an UNLOCKED disc selected that is marked as discarded (discard badge on the " +
            "tile, bottom-right hint shows 'R Remove Discard'). Note: a disc cannot be locked and discarded at the " +
            "same time — locking a discarded disc clears the discard mark, and discarding a locked disc asks for " +
            "confirmation (capture that popup as 'discard_locked_confirm' instead)."),
        new("warehouse_top_count",
            "Storage scrolled to the top (title + inventory count visible)",
            WarehouseGroup,
            Required: false,
            "Storage scrolled all the way to the top so the header 'Drive Disc Storage [ current / capacity ]' and " +
            "the inventory count are fully visible."),
        new("discard_locked_confirm",
            "Confirm discarding a locked disc (popup)",
            WarehouseGroup,
            Required: false,
            "Select a LOCKED disc and press R (Discard). The popup 'This Drive Disc is locked. Switch it to " +
            "discarded status?' with Cancel / Confirm appears. Capture the popup and choose Cancel so the disc " +
            "stays locked."),
        new("warehouse_filter_closed",
            "Warehouse filter button (drawer closed, no filters active)",
            WarehouseFilterGroup,
            Required: true,
            "Open Drive Disc Storage, open the Drive Disc Filter drawer from the funnel/Filter button, press Reset, " +
            "close the drawer with X, and scroll the list to the top. Capture the unfiltered storage screen with the " +
            "bottom-left Filter button visible and the header count readable. Do not change any disc state."),
        new("warehouse_filter_open_empty",
            "Warehouse filter drawer open and reset",
            WarehouseFilterGroup,
            Required: true,
            "Open the Drive Disc Filter drawer in Drive Disc Storage and press its Reset button so no Set, Rarity, " +
            "Drive Disc Status, Partition, Main Stat or Sub-Stat filter is active. Capture the whole drawer with " +
            "Set / Select, the Partition buttons 1-6, Reset and the X close button visible. Note whether any section " +
            "required scrolling the drawer."),
        new("warehouse_filter_partition_set",
            "Warehouse filter drawer with a partition and set selected",
            WarehouseFilterGroup,
            Required: true,
            "Starting from the reset drawer, select ONE Partition (for example Partition 2) FIRST, then open Set " +
            "and choose ONE set and confirm it. Leave the drawer OPEN. Capture the selected Partition button and " +
            "the Set row (whatever text or count it shows after a set is chosen), with the filtered grid visible " +
            "behind the drawer."),
        new("warehouse_filter_applied",
            "Warehouse filtered list (drawer closed, short result)",
            WarehouseFilterGroup,
            Required: true,
            "Close the filter drawer while keeping the Partition + Set filter from the previous shot. Pick a " +
            "combination that leaves fewer than one full page of discs if possible, scroll the list to the top, " +
            "and capture the filtered grid, the storage header count and the selected filter indicator next to the " +
            "Filter button. This shows whether the header count changes when a filter is active and how a short " +
            "list with empty grid cells looks."),
        new("warehouse_filter_applied_scroll",
            "Warehouse filtered list with more than one page",
            WarehouseFilterGroup,
            Required: false,
            "With a Partition + Set filter that leaves more than one page of discs applied, capture the filtered " +
            "list scrolled partway down with the scrollbar thumb visible. This calibrates scrolling and the end of " +
            "a filtered list. Press Reset when finished so no warehouse filter is left active."),
        new("lock_key_hint",
            "Lock key hint ('T Lock' / 'T Unlock')",
            KeysGroup,
            Required: true,
            "The key hints are at the bottom-right of the Drive Disc Storage screen: T toggles Lock / Unlock and R " +
            "toggles Discard / Remove Discard. With an unlocked disc selected, capture the screen showing the " +
            "'T Lock' hint. Do not press the key."),
        new("discard_key_hint",
            "Discard key hint ('R Discard' / 'R Remove Discard')",
            KeysGroup,
            Required: true,
            "With an unlocked disc selected that is NOT marked as discarded, capture the screen showing the " +
            "'R Discard' hint at the bottom-right. Do not press the key."),
        new("agent_name_header",
            "Agent name header (Details → Base Stats / Character screen)",
            AgentGroup,
            Required: true,
            "The agent's name is NOT shown on the Equipment tab. Open the agent's Details screen on the Base Stats " +
            "tab: the name is shown in the AGENT INFO header (and in the agent bar at the top). Use an agent whose " +
            "English name has two words if possible (for example 'Zhu Yuan' or 'Soldier 11')."),
        new("agent_equipment_screen",
            "Agent Equipment tab (disc loadout + selected disc)",
            AgentGroup,
            Required: true,
            "Open the same agent's Details → Equipment tab. The agent name is not shown here: capture the Drive " +
            "Disc loadout slots on the right with a disc selected so the selected disc and its detail preview are " +
            "visible. If a disc slot's list is opened, capture that as 'agent_slot_list' too."),
        new("agent_name_header_multi",
            "Agent name headers for 3-5 distinct agents (Base Stats tab)",
            AgentGroup,
            Required: true,
            "Capture the Details → Base Stats screen for at least 3-5 different agents, including one with a single-word " +
            "name and one with a two-word name (e.g. 'Robin', 'Zhu Yuan', 'Soldier 11'), so agent-name OCR templates " +
            "cover the full range. Agent bar must be visible at the top."),
        new("agent_bar_left_end",
            "Agent bar scrolled to the left end",
            AgentGroup,
            Required: true,
            "On the Details screen, scroll/cycle the agent bar all the way left so the first agent is selected and the " +
            "left arrow is disabled/absent. Capture the header area."),
        new("agent_bar_right_end",
            "Agent bar scrolled to the right end",
            AgentGroup,
            Required: true,
            "Cycle the agent bar all the way right so the last agent is selected and the right arrow is disabled/absent. " +
            "Capture the header area."),
        new("equipment_slot_occupied",
            "Equipment tab with one occupied slot selected",
            AgentGroup,
            Required: true,
            "Equipment tab with a disc equipped in at least one slot and that slot selected, so the selected-disc preview " +
            "panel shows a one-line title (e.g. 'Yunkui Tales [ 1 ]')."),
        new("equipment_slot_wrapped_title",
            "Selected disc preview with a wrapped two-line title",
            AgentGroup,
            Required: true,
            "Select a disc whose name wraps onto two lines (e.g. 'Bunny in Wonderland' / '[ 1 ]') so the preview panel " +
            "shows the title on two lines and the level pill + stat rows are shifted down."),
        new("equipment_disc_grid_top",
            "Equipment disc grid scrolled to top (scrollbar visible)",
            AgentGroup,
            Required: true,
            "Open a slot's disc list and scroll to the very top; capture the left 4x5 disc grid with the vertical " +
            "scrollbar at the left edge (top/bottom arrows visible)."),
        new("equipment_disc_grid_bottom",
            "Equipment disc grid scrolled to bottom (scrollbar visible)",
            AgentGroup,
            Required: true,
            "Scroll the same slot list to the very bottom and capture it, so scrollbar thumb position at both extremes " +
            "is calibrated."),
        new("equipment_disc_grid_middle",
            "Equipment disc grid mid-scroll (scrollbar visible)",
            AgentGroup,
            Required: false,
            "Scroll the slot list to a middle position and capture it, for validating thumb displacement per wheel notch."),
        new("agent_slot_list",
            "Slot disc list opened (Filter / Compare / Recommend / Dismantle)",
            AgentGroup,
            Required: false,
            "Open a disc slot from the Equipment tab so its disc list is shown (Filter button at top-left; " +
            "Compare / Recommend / Unequip All / Enhance / Equip or Replace at the bottom)."),
        new("agent_filter_closed",
            "Agent slot-list filter button (drawer closed, no filters active)",
            AgentFilterGroup,
            Required: true,
            "Open an agent's Equipment tab, click one drive disc slot so its disc list appears, open the Drive Disc " +
            "Filter drawer from the Filter button at the top-left, press Reset, and close the drawer with X. Scroll " +
            "the slot list to the top and capture the list with the Filter button visible. Do not equip, replace or " +
            "remove anything."),
        new("agent_filter_open_empty",
            "Agent filter drawer open and reset",
            AgentFilterGroup,
            Required: true,
            "With the slot disc list open, open the Drive Disc Filter drawer and press Reset so no Set, Drive Disc " +
            "Status, Rarity, Main Stat or Sub-Stat filter is active. Capture the whole drawer with Set / Select, " +
            "the other sections and Reset / X visible. This drawer has no Partition section; note whether any " +
            "section required scrolling."),
        new("agent_filter_set_selected",
            "Agent filter drawer with a set selected",
            AgentFilterGroup,
            Required: true,
            "From the reset agent filter drawer, open Set and choose ONE set, confirm it, and leave the drawer OPEN. " +
            "Capture the Set row (whatever text or count it shows after a set is chosen) and the filtered slot " +
            "list behind the drawer."),
        new("agent_filter_applied",
            "Agent slot list filtered by set (drawer closed, short result)",
            AgentFilterGroup,
            Required: true,
            "Close the drawer while keeping the selected set. Use a set that has only a few discs for this slot if " +
            "possible, scroll the list to the top, and capture the filtered 4x5 disc grid with any active-filter " +
            "indicator next to the Filter button. This shows how empty grid cells and a list without a scrollbar " +
            "look. Press Reset when finished so no agent filter is left active."),
        new("filter_sets_empty",
            "Filter Sets dialog open with no sets selected",
            FilterSetsGroup,
            Required: true,
            "Open the Drive Disc Filter drawer in either menu (warehouse or agent slot list), press Set / Select to " +
            "open the Filter Sets dialog, press Reset in the dialog so the selected column shows EMPTY, and capture " +
            "the whole dialog: selected column, set grid with icons/names/counts, Reset and Confirm Filter."),
        new("filter_sets_one_selected",
            "Filter Sets dialog with one set selected",
            FilterSetsGroup,
            Required: true,
            "In the Filter Sets dialog, click ONE set tile (for example the first set) so it moves into the selected " +
            "column on the left, but do NOT press Confirm Filter yet. Capture the dialog showing the selected set " +
            "on the left and the tile's selected state on the right."),
        new("filter_sets_multiple_selected",
            "Filter Sets dialog with several sets selected",
            FilterSetsGroup,
            Required: true,
            "In the same dialog, select two or three different sets. Capture how multiple selected sets are listed " +
            "on the left (and whether the right-hand grid scrolls, hides them or marks them). Leave the dialog open " +
            "only for this capture; afterwards close or reset it so no filter is left active."),
        new("filter_sets_scrolled",
            "Filter Sets dialog scrolled to later sets",
            FilterSetsGroup,
            Required: false,
            "Open the Filter Sets dialog with one set selected, then scroll the right-hand set grid down (to the " +
            "oldest sets). Capture the scrolled grid, its scrollbar if any, and the selected set still shown on the " +
            "left. Close/reset the dialog afterwards."),
        new("equip_replace_button",
            "Equip / Replace button",
            ExtraGroup,
            Required: false,
            "The slot disc list with a disc selected so the Equip or Replace button is visible next to the agent's " +
            "disc loadout. Do not confirm a swap."),
        new("owner_switch_prompt",
            "Owner-switch prompt ('currently equipped by …')",
            ExtraGroup,
            Required: false,
            "The confirmation prompt shown when equipping a disc that another agent currently wears " +
            "('<Disc> [n] is currently equipped by <Agent>. Switch?'). Capture it and choose Cancel so nothing " +
            "changes."),
    ];

    public static CalibrationShot? Find(string id) =>
        Shots.FirstOrDefault(shot => string.Equals(shot.Id, id, StringComparison.OrdinalIgnoreCase));

    public static int RequiredCount => Shots.Count(shot => shot.Required);
}
