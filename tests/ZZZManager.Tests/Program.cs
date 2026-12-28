using System.Drawing;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ZZZManager.Core;
using ZZZManager.Scanning;
using ZZZManager.Server;

internal static class Program
{
    private static readonly List<string> Failures = new();
    private static int _passed;

    private static async Task<int> Main()
    {
        var catalogs = GameCatalogs.LoadDefault();

        Run("catalogs: English names and stat keys", () => TestCatalogs(catalogs));
        Run("validation: accepted and rejected discs/requests", () => TestValidation(catalogs));
        Run("stat tables: infer upgrades from display values", TestUpgradeInference);
        Run("stat tables: main stat expected values", TestMainStatValues);
        Run("matcher: fingerprint and substat matching", TestMatcher);
        Run("agent name: ambiguity disambiguation", TestAgentNameAmbiguity);
        Run("matcher: duplicate tie-breaking", TestDuplicateTieBreaking);
        Run("panel: English OCR panel -> fingerprint", () => TestPanelInterpretation(catalogs));
        Run("probe: lock/discard/rarity pixel state", () => TestStateProbe(catalogs));
        Run("profile: in-game filter layouts", TestFilterLayoutProfiles);
        Run("filter: OCR set names in dialog capture", () => TestFilterSetNameOcr(catalogs));
        Run("filter: planner batches, step order and set matching", () => TestFilterPlanner(catalogs));
        Run("filter: +filtered walk plans (empty, one page, partial rows)", TestFilteredWalk);
        Run("filter: settings filter default on", TestFilterSettings);
        Run("filter: occupancy probe on synthetic tiles", () => TestFilterOccupancy(catalogs));
Run("probe: region capture matches full-frame probes", TestProbeRegionMapping);
        await RunAsync("filter: controller apply order, verify and cleanup", () => TestFilterController(catalogs));
        await RunAsync("filter: executor batching, fallback and cleanup", () => TestFilterExecutor(catalogs));
        Run("scroll: row shift decision", TestRowMotion);
        Run("scroll: edge-safe warehouse walk plan", TestWalkPlan);
        Run("scroll: scrollbar thumb probe and motion decisions", TestScrollbarProbeAndMotion);
        Run("scan: dense panel-change probe", TestPanelChangeProbe);
        Run("scroll: full warehouse walk coverage and edge safety", TestWalkCoverage);
        Run("zod: live feed snapshot parsing and context", () => TestZodModels(catalogs));
        Run("verify: scan result -> instruction status", () => TestWarehouseVerifier(catalogs));
        await RunAsync("verify: executor caches the scan per job", () => TestVerifyExecutor(catalogs));
        await RunAsync("action: T/R executor presses and verifies", () => TestActionExecutor());
        await RunAsync("action: executor caches the scan per job", () => TestActionExecutorScanCache());
        Run("json: wire shapes and snake_case statuses", TestWireJson);
        Run("settings: origin policy", TestOriginPolicy);
        Run("updates: GitHub release parsing and version compare", TestAppUpdate);
        Run("diagnostics: failure state, screenshot, log and export", TestFailureDiagnostics);
        Run("capture: default backend stays on proven GDI capture", TestDefaultCaptureMode);
        Run("equip: UI text parsing, prompt probe and capture OCR", () => TestEquipUi(catalogs));
        await RunAsync("equip: executor equip, owner switch, unequip, dry run and failures", TestEquipExecutor);
        Run("tune: UI text parsing, stat matching and profile layout", () => TestTuneUi(catalogs));
        Run("tune: OCR on tuning screen captures", () => TestTuneCaptureOcr(catalogs));
        await RunAsync("tune: executor flow, dry run and failures", TestTuneExecutor);
        await RunAsync("server: tune flow and validation", TestTuneServer);
        Run("upgrade: UI text parsing and profile layout", () => TestUpgradeUi(catalogs));
        Run("upgrade: disc match ignores level and optional substats", TestUpgradeMatch);
        Run("validation: upgrade requests", () => TestUpgradeValidation(catalogs));
        await RunAsync("upgrade: executor flow, add/upgrade loop, dry run and failures", TestUpgradeExecutor);
        await RunAsync("server: upgrade flow and validation", TestUpgradeServer);
        Run("dismantle: UI text parsing and profile layout", TestDismantleUi);
        Run("validation: dismantle-discarded requests", TestDismantleValidation);
        await RunAsync("dismantle: discarded-discs flow, dry run and failures", TestDismantleExecutor);
        await RunAsync("server: dismantle-discarded flow and validation", TestDismantleServer);
        await RunAsync("job engine: failure diagnostics hook", TestJobFailureHook);

        await RunAsync("server: health, CORS, preflight, idle status", TestServerBasics);
        await RunAsync("server: min-max job indicator hold", TestMinMaxIndicator);
        await RunAsync("server: lock job lifecycle and result summary", TestLockJobLifecycle);
        await RunAsync("server: merged lock + discard triage job lifecycle", TestMergedTriageJobLifecycle);
        await RunAsync("server: busy -> 409 and running progress", TestBusyAndProgress);
        await RunAsync("server: disabled -> 503", TestDisabled);
        await RunAsync("server: validation and JSON errors -> 400", TestServerValidationErrors);
        await RunAsync("server: equip and dismantle flows", TestEquipAndDismantle);
        await RunAsync("server: dry-run flag reaches executor", TestDryRun);
        await RunAsync("server: cancellation -> aborted", TestCancellation);
        await RunAsync("server: misc routes, methods, body limit", TestServerMisc);
        await RunAsync("placeholder executor fails closed", TestPlaceholderExecutor);

        Console.WriteLine();
        Console.WriteLine($"{_passed} passed, {Failures.Count} failed");
        return Failures.Count == 0 ? 0 : 1;
    }

    // ---------------------------------------------------------------------------------------------
    // Test harness helpers
    // ---------------------------------------------------------------------------------------------

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"PASS  {name}");
        }
        catch (Exception ex)
        {
            Failures.Add($"{name}: {ex.Message}");
            Console.WriteLine($"FAIL  {name}: {ex.Message}");
        }
    }

    private static async Task RunAsync(string name, Func<Task> test)
    {
        try
        {
            await test();
            _passed++;
            Console.WriteLine($"PASS  {name}");
        }
        catch (Exception ex)
        {
            Failures.Add($"{name}: {ex.Message}");
            Console.WriteLine($"FAIL  {name}: {ex.Message}");
        }
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void AssertEqual<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new Exception($"{what}: expected '{expected}', got '{actual}'");
        }
    }

    private static void AssertContains(string text, string expected, string what)
    {
        if (!text.Contains(expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new Exception($"{what}: expected '{text}' to contain '{expected}'");
        }
    }

    private sealed record Reply(
        int Status,
        string Body,
        string? AllowOrigin,
        string? AllowMethods,
        string? AllowHeaders,
        string? AllowPrivateNetwork);

    private static async Task<Reply> SendAsync(
        HttpClient http,
        HttpMethod method,
        string path,
        string? json = null,
        string? origin = null,
        IEnumerable<(string Name, string Value)>? headers = null,
        string? host = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (host is not null)
        {
            request.Headers.Host = host;
        }

        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        if (headers is not null)
        {
            foreach (var (name, value) in headers)
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using var response = await http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        string? Header(string name) =>
            response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
        return new Reply(
            (int)response.StatusCode,
            body,
            Header("Access-Control-Allow-Origin"),
            Header("Access-Control-Allow-Methods"),
            Header("Access-Control-Allow-Headers"),
            Header("Access-Control-Allow-Private-Network"));
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient http, string path, int expectedStatus = 200)
    {
        var reply = await SendAsync(http, HttpMethod.Get, path);
        AssertEqual(expectedStatus, reply.Status, $"GET {path} status ({reply.Body})");
        using var doc = JsonDocument.Parse(reply.Body);
        return doc.RootElement.Clone();
    }

    private static async Task<JsonElement> WaitForCompletedAsync(HttpClient http, string jobId, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            var status = await GetJsonAsync(http, "/status");
            if (status.GetProperty("state").GetString() == "completed"
                && status.TryGetProperty("jobId", out var id)
                && id.GetString() == jobId)
            {
                return status;
            }

            await Task.Delay(10);
        }

        throw new Exception($"Job {jobId} did not complete within {timeoutMs} ms");
    }

    private static async Task<JsonElement> WaitForRunningAsync(HttpClient http, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            var status = await GetJsonAsync(http, "/status");
            if (status.GetProperty("state").GetString() == "running")
            {
                return status;
            }

            await Task.Delay(10);
        }

        throw new Exception("Job did not enter running state");
    }

    // ---------------------------------------------------------------------------------------------
    // Test data
    // ---------------------------------------------------------------------------------------------

    private static DiscSubstatDto Sub(string key, int? upgrades = 1, double? value = null) =>
        new() { Key = key, Upgrades = upgrades, Value = value };

    private static DiscDto MakeDisc(
        string id = "d1",
        string slotKey = "4",
        string rarity = "S",
        int level = 15,
        string mainStatKey = "crit_",
        IEnumerable<DiscSubstatDto>? substats = null,
        string? location = "",
        bool? locked = false)
    {
        return new DiscDto
        {
            Id = id,
            SetKey = "WoodpeckerElectro",
            SlotKey = slotKey,
            Rarity = rarity,
            Level = level,
            MainStatKey = mainStatKey,
            Substats = (substats ?? new[]
            {
                Sub("crit_dmg_", 2),
                Sub("atk_", 2),
                Sub("def", 1),
                Sub("hp", 1),
            }).ToList(),
            Location = location,
            Lock = locked,
        };
    }

    private static string LockJson(params DiscDto[] discs)
    {
        return JsonSerializer.Serialize(new LockRequest { Lock = discs.ToList(), Unlock = new List<DiscDto>() });
    }

    private static string LockJson(IEnumerable<DiscDto> lockDiscs, IEnumerable<DiscDto> unlockDiscs)
    {
        return JsonSerializer.Serialize(new LockRequest { Lock = lockDiscs.ToList(), Unlock = unlockDiscs.ToList() });
    }

    private static string DismantleJson(params DiscDto[] discs)
    {
        return JsonSerializer.Serialize(new DismantleRequest { Dismantle = discs.ToList() });
    }

    private static string EquipJson(IEnumerable<(DiscDto Disc, string Location)> entries)
    {
        return JsonSerializer.Serialize(new EquipRequest
        {
            Equip = entries.Select(e => new EquipInstruction { Disc = e.Disc, Location = e.Location }).ToList(),
        });
    }

    // ---------------------------------------------------------------------------------------------
    // Core tests
    // ---------------------------------------------------------------------------------------------

    private static void TestCatalogs(GameCatalogs catalogs)
    {
        AssertEqual("Woodpecker Electro", catalogs.DiscSetName("WoodpeckerElectro"), "set name");
        AssertEqual("Zhu Yuan", catalogs.AgentName("ZhuYuan"), "agent name");
        AssertEqual("CRIT DMG", catalogs.StatLabel("crit_dmg_"), "stat label");
        AssertTrue(catalogs.IsKnownAgentKey("Ellen"), "Ellen agent key");
        AssertTrue(!catalogs.IsKnownAgentKey("NotAnAgent"), "unknown agent key");
        AssertTrue(catalogs.IsKnownDiscSet("YunkuiTales"), "YunkuiTales set");
        AssertTrue(catalogs.IsKnownSubStatKey("anomProf"), "anomProf substat key");
        AssertTrue(!catalogs.IsKnownSubStatKey("nope"), "unknown substat key");
        AssertTrue(catalogs.SlotMainStatKeys.TryGetValue("4", out var slot4) && slot4.Contains("crit_"), "slot 4 main stats");
        AssertTrue(catalogs.SlotMainStatKeys.TryGetValue("5", out var slot5) && slot5.Contains("electric_dmg_"), "slot 5 main stats");
    }

    private static void TestValidation(GameCatalogs catalogs)
    {
        // Accepted requests.
        AssertEqual(0, JobValidation.ValidateLock(new LockRequest { Lock = new() { MakeDisc("a") } }, catalogs).Count, "valid lock");
        AssertEqual(0, JobValidation.ValidateLock(
            new LockRequest { Unlock = new() { MakeDisc("u") } }, catalogs).Count, "valid unlock only");
        AssertEqual(0, JobValidation.ValidateLock(
            new LockRequest { Lock = new() { MakeDisc("a") }, Unlock = new() { MakeDisc("b") } }, catalogs).Count, "lock + unlock");
        AssertEqual(0, JobValidation.ValidateLock(
            new LockRequest
            {
                Lock = new() { MakeDisc("a") },
                Unlock = new() { MakeDisc("b") },
                Dismantle = new() { MakeDisc("d", locked: false) },
                Unmark = new() { MakeDisc("u") },
            }, catalogs).Count, "merged lock + unlock + dismantle + unmark");
        AssertEqual(0, JobValidation.ValidateDismantle(new DismantleRequest { Dismantle = new() { MakeDisc("d", locked: false) } }, catalogs).Count, "valid dismantle");
        AssertEqual(0, JobValidation.ValidateDismantle(
            new DismantleRequest { Dismantle = new() { MakeDisc("d", locked: false) }, Unmark = new() { MakeDisc("u", locked: true) } }, catalogs).Count,
            "dismantle + unmark");
        AssertEqual(0, JobValidation.ValidateEquip(
            new EquipRequest { Equip = new() { new EquipInstruction { Disc = MakeDisc("e"), Location = "ZhuYuan" } } }, catalogs).Count,
            "valid equip");
        AssertEqual(0, JobValidation.ValidateEquip(
            new EquipRequest { Equip = new() { new EquipInstruction { Disc = MakeDisc("e"), Location = "" } } }, catalogs).Count,
            "valid unequip");

        // Empty / null requests.
        AssertContains(string.Join(";", JobValidation.ValidateLock(new LockRequest(), catalogs)), "at least one", "empty lock");
        AssertContains(string.Join(";", JobValidation.ValidateLock(null, catalogs)), "JSON object", "null lock");
        AssertContains(string.Join(";", JobValidation.ValidateDismantle(new DismantleRequest(), catalogs)), "at least one", "empty dismantle");
        AssertContains(string.Join(";", JobValidation.ValidateEquip(new EquipRequest(), catalogs)), "at least one", "empty equip");

        // Batch limit (300 accepted, 301 rejected).
        var batch300 = Enumerable.Range(0, 300).Select(i => MakeDisc($"b{i}")).ToList();
        AssertEqual(0, JobValidation.ValidateLock(new LockRequest { Lock = batch300 }, catalogs).Count, "300 instructions");
        var batch301 = Enumerable.Range(0, 301).Select(i => MakeDisc($"b{i}")).ToList();
        AssertContains(string.Join(";", JobValidation.ValidateLock(new LockRequest { Lock = batch301 }, catalogs)), "at most 300", "301 instructions");

        // Id rules.
        AssertContains(string.Join(";", JobValidation.ValidateLock(
            new LockRequest { Lock = new() { MakeDisc("") } }, catalogs)), "id is required", "missing id");
        AssertContains(string.Join(";", JobValidation.ValidateLock(
            new LockRequest { Lock = new() { MakeDisc("same") }, Unlock = new() { MakeDisc("same") } }, catalogs)),
            "duplicate instruction id", "duplicate id across lists");
        AssertContains(string.Join(";", JobValidation.ValidateLock(
            new LockRequest { Lock = new() { MakeDisc("same") }, Dismantle = new() { MakeDisc("same") } }, catalogs)),
            "duplicate instruction id", "duplicate id across lock and dismantle");
        AssertContains(string.Join(";", JobValidation.ValidateLock(
            new LockRequest { Lock = new() { MakeDisc("a") }, Dismantle = new() { MakeDisc("d", locked: true) } }, catalogs)),
            "locked discs cannot be marked as discarded", "merged dismantle rejects lock true");

        // Field rules.
        DiscDto Bad(Action<DiscDto> mutate)
        {
            var disc = MakeDisc("x");
            mutate(disc);
            return disc;
        }

        string Errors(DiscDto disc) => string.Join(";", JobValidation.ValidateLock(new LockRequest { Lock = new() { disc } }, catalogs));

        AssertContains(Errors(Bad(d => d.SetKey = " ")), "setKey is required", "setKey");
        AssertContains(Errors(Bad(d => d.MainStatKey = "")), "mainStatKey is required", "mainStatKey");
        AssertContains(Errors(Bad(d => d.SlotKey = "7")), "slotKey must be 1-6", "slotKey");
        AssertContains(Errors(Bad(d => d.SlotKey = "0")), "slotKey must be 1-6", "slotKey 0");
        AssertContains(Errors(Bad(d => d.Rarity = "X")), "rarity must be S, A or B", "rarity");
        AssertContains(Errors(Bad(d => d.Level = 16)), "cap of 15", "S level cap");
        AssertEqual(0, JobValidation.ValidateLock(new LockRequest { Lock = new() { Bad(d => d.Level = 15) } }, catalogs).Count, "S level 15");
        AssertEqual(0, JobValidation.ValidateLock(new LockRequest { Lock = new() { Bad(d => { d.Rarity = "A"; d.Level = 12; }) } }, catalogs).Count, "A level 12");
        AssertContains(Errors(Bad(d => { d.Rarity = "A"; d.Level = 13; })), "cap of 12", "A level 13");
        AssertEqual(0, JobValidation.ValidateLock(new LockRequest { Lock = new() { Bad(d => { d.Rarity = "B"; d.Level = 9; }) } }, catalogs).Count, "B level 9");
        AssertContains(Errors(Bad(d => { d.Rarity = "B"; d.Level = 10; })), "cap of 9", "B level 10");
        AssertContains(Errors(Bad(d => d.Level = -1)), "0 or greater", "negative level");
        AssertContains(Errors(Bad(d => d.Substats = new())), "at least one substat", "no substats");
        AssertContains(Errors(Bad(d => d.Substats!.Add(Sub("pen", 1)))), "at most 4 substats", "5 substats");
        AssertContains(Errors(Bad(d => d.Substats = new() { Sub("atk_", 1), Sub("atk_", 2) })), "duplicate substat key", "duplicate substat");
        AssertContains(Errors(Bad(d => d.Substats = new() { Sub("crit_", 1) })), "equals the main stat", "substat == main stat");
        AssertContains(Errors(Bad(d => d.Substats = new() { Sub("atk_", 0) })), "upgrades must be at least 1", "upgrades 0");
        AssertContains(Errors(Bad(d => d.Substats = new() { Sub("atk_", null, -1) })), "finite non-negative", "negative value");
        AssertContains(Errors(Bad(d => d.Substats = new() { Sub("atk_", null, double.NaN) })), "finite non-negative", "NaN value");
        AssertEqual(0, JobValidation.ValidateLock(
            new LockRequest { Lock = new() { Bad(d => d.Substats = new() { Sub("atk_", null, 0.03) }) } }, catalogs).Count,
            "value-only substat");

        // Dismantle rejects lock: true discs.
        AssertContains(string.Join(";", JobValidation.ValidateDismantle(
            new DismantleRequest { Dismantle = new() { MakeDisc("d", locked: true) } }, catalogs)),
            "locked discs cannot be marked as discarded", "dismantle locked");

        // Equip location must be a known agent key or empty.
        AssertContains(string.Join(";", JobValidation.ValidateEquip(
            new EquipRequest { Equip = new() { new EquipInstruction { Disc = MakeDisc("e"), Location = "NoSuchAgent" } } }, catalogs)),
            "unknown location agent key", "unknown agent key");
        AssertContains(string.Join(";", JobValidation.ValidateEquip(
            new EquipRequest { Equip = new() { new EquipInstruction { Disc = null, Location = "Ellen" } } }, catalogs)),
            "disc is required", "missing disc");
    }

    private static void TestUpgradeInference()
    {
        (string Key, string Rarity, double Value, bool Percent, int Expected)[] cases =
        {
            ("crit_dmg_", "S", 4.8, true, 1),
            ("crit_dmg_", "S", 9.6, true, 2),
            ("crit_dmg_", "S", 14.4, true, 3),
            ("crit_dmg_", "S", 28.8, true, 6),
            ("pen", "S", 36, false, 4),
            ("anomProf", "S", 18, false, 2),
            ("atk", "S", 57, false, 3),
            ("hp", "S", 112, false, 1),
            ("hp_", "S", 3, true, 1),
            ("def_", "S", 4.8, true, 1),
            ("crit_", "S", 2.4, true, 1),
            ("def", "S", 15, false, 1),
            ("crit_dmg_", "A", 3.2, true, 1),
            ("crit_dmg_", "A", 6.4, true, 2),
            ("crit_dmg_", "B", 1.6, true, 1),
            ("pen", "A", 12, false, 2),
            ("hp", "B", 156, false, 4),
            // OCR noise inside the 3.5% tolerance snaps to the roll count.
            ("crit_dmg_", "S", 4.9, true, 1),
        };
        foreach (var (key, rarity, value, percent, expected) in cases)
        {
            AssertTrue(DiscStatTables.TryInferUpgrades(key, rarity, value, percent, out var upgrades),
                $"expected {key}/{rarity} {value}{(percent ? "%" : "")} to infer");
            AssertEqual(expected, upgrades, $"{key}/{rarity} {value}{(percent ? "%" : "")}");
        }

        (string Key, string Rarity, double Value, bool Percent)[] invalid =
        {
            ("pen", "S", 10, false),
            ("crit_dmg_", "S", 4.0, true),
            ("crit_dmg_", "S", 5.2, true),
            ("crit_dmg_", "S", 0, true),
            ("crit_dmg_", "S", -4.8, true),
            ("crit_", "S", 2.4, false), // percent value without percent flag
            ("unknown", "S", 9, false),
            ("pen", "X", 9, false),
        };
        foreach (var (key, rarity, value, percent) in invalid)
        {
            AssertTrue(!DiscStatTables.TryInferUpgrades(key, rarity, value, percent, out _),
                $"expected {key}/{rarity} {value} to be rejected");
        }

        AssertEqual(6, DiscStatTables.MaxRollsPerSubstat("S"), "S max rolls per substat");
        AssertEqual(5, DiscStatTables.MaxRollsPerSubstat("A"), "A max rolls per substat");
        AssertEqual(4, DiscStatTables.MaxRollsPerSubstat("B"), "B max rolls per substat");
        AssertEqual(3, DiscStatTables.TotalRollsLowerBound("S", 0), "S lvl0 lower");
        AssertEqual(4, DiscStatTables.TotalRollsUpperBound("S", 0), "S lvl0 upper");
        AssertEqual(8, DiscStatTables.TotalRollsLowerBound("S", 15), "S lvl15 lower");
        AssertEqual(9, DiscStatTables.TotalRollsUpperBound("S", 15), "S lvl15 upper");
        AssertEqual(6, DiscStatTables.TotalRollsLowerBound("A", 12), "A lvl12 lower");
        AssertEqual(7, DiscStatTables.TotalRollsUpperBound("A", 12), "A lvl12 upper");
    }

    private static void TestMainStatValues()
    {
        AssertTrue(DiscStatTables.TryGetExpectedMainStatValue("S", "hp", 15, out var hp15), "hp S lvl15");
        AssertTrue(Math.Abs(hp15 - 2200) < 0.001, $"hp S lvl15 expected 2200, got {hp15}");
        AssertTrue(DiscStatTables.TryGetExpectedMainStatValue("S", "hp", 6, out var hp6), "hp S lvl6");
        AssertTrue(Math.Abs(hp6 - 1210) < 0.001, $"hp S lvl6 expected 1210, got {hp6}");
        AssertTrue(DiscStatTables.TryGetExpectedMainStatValue("S", "electric_dmg_", 0, out var ed0), "electric dmg S lvl0");
        AssertTrue(Math.Abs(ed0 - 0.075) < 1e-9, $"electric dmg S lvl0 expected 0.075, got {ed0}");
        AssertTrue(DiscStatTables.TryGetExpectedMainStatValue("S", "crit_dmg_", 15, out var cd15), "crit dmg S lvl15");
        AssertTrue(Math.Abs(cd15 - 0.48) < 1e-9, $"crit dmg S lvl15 expected 0.48, got {cd15}");

        AssertTrue(DiscStatTables.MainStatValueMatches("S", "hp", 15, 2200, false), "hp 2200 matches");
        AssertTrue(!DiscStatTables.MainStatValueMatches("S", "hp", 15, 1300, false), "hp 1300 does not match");
        AssertTrue(DiscStatTables.MainStatValueMatches("S", "electric_dmg_", 0, 7.5, true), "7.5% matches lvl0");
        AssertTrue(!DiscStatTables.MainStatValueMatches("S", "electric_dmg_", 0, 0.075, true), "0.075% does not match");
        AssertTrue(!DiscStatTables.MainStatValueMatches("S", "hp", 16, 2200, false), "level out of range");
    }

    private static ObservedDisc Observed(
        DiscDto dto,
        string location = "",
        bool locked = false,
        bool discarded = false)
    {
        return new ObservedDisc(
            dto.SetKey,
            dto.SlotKey,
            dto.Rarity,
            dto.Level,
            dto.MainStatKey,
            (dto.Substats ?? new()).Select(s => new ObservedSubstat(s.Key, s.Upgrades, s.Value)).ToList(),
            location,
            locked,
            discarded);
    }

    private static void TestMatcher()
    {
        var dto = MakeDisc("m");

        // Reordered substats still match.
        var reordered = dto.Substats!.AsEnumerable().Reverse().ToList();
        var observed = new ObservedDisc(
            dto.SetKey, dto.SlotKey, dto.Rarity, dto.Level, dto.MainStatKey,
            reordered.Select(s => new ObservedSubstat(s.Key!, s.Upgrades)).ToList());
        AssertTrue(DiscMatcher.Matches(dto, observed), "reordered substats match");

        // Identity fields must match.
        AssertTrue(!DiscMatcher.Matches(dto, Observed(new DiscDto
            { SetKey = "HormonePunk", SlotKey = "4", Rarity = "S", Level = 15, MainStatKey = "crit_", Substats = dto.Substats })), "set mismatch");
        AssertTrue(!DiscMatcher.Matches(dto, Observed(new DiscDto
            { SetKey = dto.SetKey, SlotKey = "5", Rarity = "S", Level = 15, MainStatKey = "crit_", Substats = dto.Substats })), "slot mismatch");
        AssertTrue(!DiscMatcher.Matches(dto, Observed(new DiscDto
            { SetKey = dto.SetKey, SlotKey = "4", Rarity = "A", Level = 15, MainStatKey = "crit_", Substats = dto.Substats })), "rarity mismatch");
        AssertTrue(!DiscMatcher.Matches(dto, Observed(new DiscDto
            { SetKey = dto.SetKey, SlotKey = "4", Rarity = "S", Level = 14, MainStatKey = "crit_", Substats = dto.Substats })), "level mismatch");
        AssertTrue(!DiscMatcher.Matches(dto, Observed(new DiscDto
            { SetKey = dto.SetKey, SlotKey = "4", Rarity = "S", Level = 15, MainStatKey = "atk_", Substats = dto.Substats })), "main stat mismatch");

        // Substat count / upgrades / keys.
        var wrongCount = new ObservedDisc(
            dto.SetKey, dto.SlotKey, dto.Rarity, dto.Level, dto.MainStatKey,
            dto.Substats!.Take(3).Select(s => new ObservedSubstat(s.Key!, s.Upgrades)).ToList());
        AssertTrue(!DiscMatcher.Matches(dto, wrongCount), "substat count mismatch");

        var wrongUpgrades = new ObservedDisc(
            dto.SetKey, dto.SlotKey, dto.Rarity, dto.Level, dto.MainStatKey,
            dto.Substats!.Select(s => new ObservedSubstat(s.Key!, s.Key == "crit_dmg_" ? 3 : s.Upgrades)).ToList());
        AssertTrue(!DiscMatcher.Matches(dto, wrongUpgrades), "upgrade count mismatch");

        var unknownUpgrades = new ObservedDisc(
            dto.SetKey, dto.SlotKey, dto.Rarity, dto.Level, dto.MainStatKey,
            dto.Substats!.Select(s => new ObservedSubstat(s.Key!, null)).ToList());
        AssertTrue(!DiscMatcher.Matches(dto, unknownUpgrades), "observed upgrades missing");

        // Value tolerance (+/-0.15) when the request supplies value instead of upgrades.
        var byValue = new DiscDto
        {
            SetKey = "WoodpeckerElectro",
            SlotKey = "4",
            Rarity = "S",
            Level = 15,
            MainStatKey = "crit_",
            Substats = new() { Sub("pen", null, 36) },
        };
        ObservedDisc Obs29(double value) => new(
            "WoodpeckerElectro", "4", "S", 15, "crit_", new[] { new ObservedSubstat("pen", null, value) });
        AssertTrue(DiscMatcher.Matches(byValue, Obs29(36.1)), "within +0.15");
        AssertTrue(DiscMatcher.Matches(byValue, Obs29(35.86)), "within -0.15");
        AssertTrue(!DiscMatcher.Matches(byValue, Obs29(36.2)), "outside +0.15");
        AssertTrue(!DiscMatcher.Matches(byValue, Obs29(35.8)), "outside -0.15");

        // Both upgrades and value supplied: both must match.
        var both = new DiscDto
        {
            SetKey = "WoodpeckerElectro",
            SlotKey = "4",
            Rarity = "S",
            Level = 15,
            MainStatKey = "crit_",
            Substats = new() { Sub("pen", 4, 36) },
        };
        AssertTrue(DiscMatcher.Matches(both, new ObservedDisc(
            "WoodpeckerElectro", "4", "S", 15, "crit_", new[] { new ObservedSubstat("pen", 4, 36.1) })), "both match");
        AssertTrue(!DiscMatcher.Matches(both, new ObservedDisc(
            "WoodpeckerElectro", "4", "S", 15, "crit_", new[] { new ObservedSubstat("pen", 3, 36.1) })), "upgrades mismatch despite value match");
        AssertTrue(!DiscMatcher.Matches(both, new ObservedDisc(
            "WoodpeckerElectro", "4", "S", 15, "crit_", new[] { new ObservedSubstat("pen", 4, 36.2) })), "value mismatch despite upgrades match");

        // Identity never depends on stored location/lock.
        AssertTrue(DiscMatcher.Matches(dto, Observed(dto, location: "Ellen", locked: true, discarded: true)), "state ignored for identity");

        // FindMatches preserves inventory order.
        var inventory = new[] { Observed(dto, location: "Ellen"), Observed(MakeDisc("other", mainStatKey: "atk_")), Observed(dto) };
        var matches = DiscMatcher.FindMatches(inventory, x => x, dto);
        AssertEqual(2, matches.Count, "match count");
        AssertEqual("Ellen", matches[0].Location, "first match in inventory order");
    }

    private static void TestAgentNameAmbiguity()
    {
        var catalogs = GameCatalogs.LoadDefault();

        // Exact full name wins over the shared-substring Soldiers.
        var anby = AgentNameRecognizer.Match("Anby Demara", catalogs);
        AssertTrue(anby.Recognized, "Anby Demara recognized");
        AssertEqual("Anby", anby.AgentKey, "exact Anby Demara");

        // Short name "Anby" must resolve to the specific "Anby Demara", not "Soldier 0 - Anby".
        var anbyShort = AgentNameRecognizer.Match("Anby", catalogs);
        AssertTrue(anbyShort.Recognized, "Anby recognized");
        AssertEqual("Anby", anbyShort.AgentKey, "Anby resolves to Anby Demara, not Soldier0Anby");

        // Billy Kid exact and its short form; not Starlight - Billy.
        var billy = AgentNameRecognizer.Match("Billy Kid", catalogs);
        AssertTrue(billy.Recognized, "Billy Kid recognized");
        AssertEqual("Billy", billy.AgentKey, "exact Billy Kid");

        var billyShort = AgentNameRecognizer.Match("Billy", catalogs);
        AssertTrue(billyShort.Recognized, "Billy recognized");
        AssertEqual("Billy", billyShort.AgentKey, "Billy resolves to Billy Kid, not StarlightBilly");

        // Wrapped two-line name with a space (Alexandrina Sebastiane).
        var alex = AgentNameRecognizer.Match("Alexandrina Sebastiane", catalogs);
        AssertTrue(alex.Recognized, "Alexandrina Sebastiane recognized");
        AssertEqual("Rina", alex.AgentKey, "Alexandrina maps to Rina");

        // OCR with a stray character is still fuzzy-matched.
        var fuzzy = AgentNameRecognizer.Match("Ben Biger", catalogs);
        AssertTrue(fuzzy.Recognized, "Ben Biger fuzzy");
        AssertEqual("Ben", fuzzy.AgentKey, "Ben Biger maps to Ben");

        // In-game full header names resolve to their short agent keys.
        AssertEqual("Nekomata", AgentNameRecognizer.Match("Nekomiya Mana", catalogs).AgentKey, "Nekomiya Mana");
        AssertEqual("Lucy", AgentNameRecognizer.Match("Luciana de Montefio", catalogs).AgentKey, "Luciana de Montefio");
        AssertEqual("Yuzuha", AgentNameRecognizer.Match("Ukinami Yuzuha", catalogs).AgentKey, "Ukinami Yuzuha");
        AssertEqual("Roxy", AgentNameRecognizer.Match("Roxy Ifrita Pryce", catalogs).AgentKey, "Roxy Ifrita Pryce");
        AssertEqual("Remielle", AgentNameRecognizer.Match("Remielle Dan", catalogs).AgentKey, "Remielle Dan");
        AssertEqual("Sigrid", AgentNameRecognizer.Match("Sigrid de L'Azur", catalogs).AgentKey, "Sigrid de L'Azur");

        // Missing spaces (common OCR quirk) still match the same agent.
        AssertEqual("Yuzuha", AgentNameRecognizer.Match("UkinamiYuzuha", catalogs).AgentKey, "spacing-insensitive compact match");

        // One OCR digit/letter slip in a long name must still pick the full name, not the short
        // "Anby" substring.
        var soldier = AgentNameRecognizer.Match("Soldier O - Anby", catalogs);
        AssertTrue(soldier.Recognized, "Soldier O - Anby recognized");
        AssertEqual("Soldier0Anby", soldier.AgentKey, "Soldier O - Anby maps to Soldier0Anby, not Anby");

        // Garbage from merged two-line OCR and ambiguous short-name readings fail closed.
        AssertTrue(!AgentNameRecognizer.Match("Aebanirinea", catalogs).Recognized, "garbage does not match");
        AssertTrue(!AgentNameRecognizer.Match("lexandrina", catalogs).Recognized, "truncated name does not match");
        AssertTrue(!AgentNameRecognizer.Match("Cobin", catalogs).Recognized, "ambiguous Robin/Corin tie fails closed");
    }

    private static void TestDuplicateTieBreaking()
    {
        var dto = MakeDisc("t");

        var unlocked = Observed(dto, locked: false);
        var locked = Observed(dto, locked: true);
        var discarded = Observed(dto, discarded: true);
        var equippedEllen = Observed(dto, location: "Ellen");
        var equippedOther = Observed(dto, location: "Lycaon");
        var unequipped = Observed(dto, location: "");

        // Lock prefers the unlocked identical disc even if the locked one comes first.
        var lockPick = DiscMatcher.SelectCandidate(new[] { locked, unlocked }, x => x, dto, DiscActionIntent.Lock);
        AssertTrue(lockPick is not null && ReferenceEquals(lockPick, unlocked), "lock picks unlocked");
        // Unlock prefers the locked one.
        var unlockPick = DiscMatcher.SelectCandidate(new[] { unlocked, locked }, x => x, dto, DiscActionIntent.Unlock);
        AssertTrue(unlockPick is not null && unlockPick.Equals(locked), "unlock picks locked");
        // Dismantle skips discarded and locked discs.
        var dismantlePick = DiscMatcher.SelectCandidate(new[] { discarded, locked, unlocked }, x => x, dto, DiscActionIntent.Dismantle);
        AssertTrue(dismantlePick is not null && dismantlePick.Equals(unlocked), "dismantle picks unlocked, not discarded");
        // Equip prefers a disc whose location differs from the target.
        var equipPick = DiscMatcher.SelectCandidate(new[] { equippedEllen, equippedOther }, x => x, dto, DiscActionIntent.Equip, "Ellen");
        AssertTrue(equipPick is not null && equipPick.Equals(equippedOther), "equip picks other-owner disc");
        // Unequip prefers an equipped disc over an already unequipped one.
        var unequipPick = DiscMatcher.SelectCandidate(new[] { unequipped, equippedEllen }, x => x, dto, DiscActionIntent.Unequip);
        AssertTrue(unequipPick is not null && unequipPick.Equals(equippedEllen), "unequip picks equipped disc");
        // When every identical disc already has the desired state, fall back to inventory order.
        var noDiff = DiscMatcher.SelectCandidate(new[] { unlocked, unlocked }, x => x, dto, DiscActionIntent.Unlock);
        AssertTrue(noDiff is not null && noDiff.Equals(unlocked), "fallback to first match");
        // No match -> null.
        var none = DiscMatcher.SelectCandidate(new[] { Observed(MakeDisc("other", mainStatKey: "atk_")) }, x => x, dto, DiscActionIntent.Lock);
        AssertEqual<ObservedDisc?>(null, none, "no candidate");
    }

    private static ParsedDiscPanel ParsePanel(IDictionary<string, string> values)
    {
        return DiscPanelText.ParsePanel(key => values.TryGetValue(key, out var value) ? value : null);
    }

    private static ParsedDiscPanel SamplePanel()
    {
        return ParsePanel(new Dictionary<string, string>
        {
            ["name"] = "Monument of the Star [1]",
            ["level"] = "Lv. 15/15",
            ["mainStat"] = "HP",
            ["mainStatValue"] = "2,200",
            ["subStat1"] = "ATK+1",
            ["subStatValue1"] = "38",
            ["subStat2"] = "DEF +2",
            ["subStatValue2"] = "14.4%",
            ["subStat3"] = "CRIT Rate",
            ["subStatValue3"] = "2.4%",
            ["subStat4"] = "ATK +1",
            ["subStatValue4"] = "6%",
        });
    }

    private static void TestPanelInterpretation(GameCatalogs catalogs)
    {
        // Real OCR text from calibration capture (unlocked Monument of the Star [1]).
        var result = DiscPanelInterpreter.Interpret(catalogs, SamplePanel(), "S");
        AssertTrue(result.IsReadable, $"sample panel readable: {result.ProblemSummary}");
        var disc = result.Disc!;
        AssertEqual("MonumentOfTheStar", disc.SetKey, "set key");
        AssertEqual("1", disc.SlotKey, "slot");
        AssertEqual("S", disc.Rarity, "rarity");
        AssertEqual(15, disc.Level, "level");
        AssertEqual("hp", disc.MainStatKey, "main stat");
        AssertEqual(4, disc.Substats.Count, "substat count");
        AssertEqual("atk", disc.Substats[0].Key, "sub1 key");
        AssertEqual(2, disc.Substats[0].Upgrades, "ATK 38 -> 2 rolls (+1 counter)");
        AssertEqual("def_", disc.Substats[1].Key, "sub2 key");
        AssertEqual(3, disc.Substats[1].Upgrades, "DEF 14.4% -> 3 rolls (+2 counter)");
        AssertEqual("crit_", disc.Substats[2].Key, "sub3 key");
        AssertEqual(1, disc.Substats[2].Upgrades, "CRIT Rate 2.4% -> 1 roll");
        AssertEqual("atk_", disc.Substats[3].Key, "sub4 key");
        AssertEqual(2, disc.Substats[3].Upgrades, "ATK 6% -> 2 rolls (+1 counter)");

        var expected = new DiscDto
        {
            Id = "m1",
            SetKey = "MonumentOfTheStar",
            SlotKey = "1",
            Rarity = "S",
            Level = 15,
            MainStatKey = "hp",
            Substats = new()
            {
                Sub("crit_", 1), Sub("atk_", 2), Sub("def_", 3), Sub("atk", 2),
            },
        };
        AssertTrue(DiscMatcher.Matches(expected, disc), "observed panel matches the ZOD-style fingerprint");

        // Real OCR text from calibration capture (locked Bloodwing Nocturne [1]).
        var bloodwing = DiscPanelInterpreter.Interpret(catalogs, ParsePanel(new Dictionary<string, string>
        {
            ["name"] = "Bloodwing Nocturne [1]",
            ["level"] = "Lv. 15/15",
            ["mainStat"] = "HP",
            ["mainStatValue"] = "2,200",
            ["subStat1"] = "PEN +3",
            ["subStatValue1"] = "36",
            ["subStat2"] = "CRIT DMG",
            ["subStatValue2"] = "4.8%",
            ["subStat3"] = "CRIT Rate",
            ["subStatValue3"] = "2.4%",
            ["subStat4"] = "ATK +2",
            ["subStatValue4"] = "57",
        }), "S");
        AssertTrue(bloodwing.IsReadable, $"bloodwing readable: {bloodwing.ProblemSummary}");
        AssertEqual("BloodwingNocturne", bloodwing.Disc!.SetKey, "bloodwing set");
        AssertEqual(4, bloodwing.Disc!.Substats[0].Upgrades, "PEN 36 -> 4 rolls (+3 counter)");
        AssertEqual(1, bloodwing.Disc!.Substats[1].Upgrades, "CRIT DMG 4.8% -> 1");
        AssertEqual(3, bloodwing.Disc!.Substats[3].Upgrades, "ATK 57 -> 3");

        // Real OCR text from capture 20261221-114151-829 (Bloodwing Nocturne [2]): the title's
        // set name OCR'd with an extra 'o' ("Bloodwingo").
        var fuzzySet = DiscPanelInterpreter.Interpret(catalogs, ParsePanel(new Dictionary<string, string>
        {
            ["name"] = "Bloodwingo Nocturne [2]",
            ["level"] = "Lv. 15/15",
            ["mainStat"] = "ATK",
            ["mainStatValue"] = "316",
            ["subStat1"] = "ATK+1",
            ["subStatValue1"] = "6%",
            ["subStat2"] = "DEF+1",
            ["subStatValue2"] = "9.6%",
            ["subStat3"] = "CRIT Rate +1",
            ["subStatValue3"] = "4.8%",
            ["subStat4"] = "DEF+1",
            ["subStatValue4"] = "30",
        }), "S");
        AssertTrue(fuzzySet.IsReadable, $"OCR-typo set readable: {fuzzySet.ProblemSummary}");
        AssertEqual("BloodwingNocturne", fuzzySet.Disc!.SetKey, "fuzzy set resolved");
        AssertEqual("2", fuzzySet.Disc!.SlotKey, "fuzzy title slot");
        AssertEqual("atk", fuzzySet.Disc!.MainStatKey, "ATK main");
        AssertEqual(4, fuzzySet.Disc!.Substats.Count, "fuzzy set substat count");

        // Real OCR text from capture 20261221-114212-213 (Bloodwing Nocturne [1], level 0):
        // the main stat value OCR'd with a leading full-width colon ("：550") and level as
        // "Lv.00/15".
        var noisyValue = DiscPanelInterpreter.Interpret(catalogs, ParsePanel(new Dictionary<string, string>
        {
            ["name"] = "Bloodwing Nocturne [1]",
            ["level"] = "Lv.00/15",
            ["mainStat"] = "HP",
            ["mainStatValue"] = "\uFF1A550",
            ["subStat1"] = "ATK",
            ["subStatValue1"] = "3%",
            ["subStat2"] = "DEF",
            ["subStatValue2"] = "15",
            ["subStat3"] = "HP",
            ["subStatValue3"] = "3%",
            ["subStat4"] = "Set Effect",
            ["subStatValue4"] = "",
        }), "S");
        AssertTrue(noisyValue.IsReadable, $"noisy-value panel readable: {noisyValue.ProblemSummary}");
        AssertEqual("hp", noisyValue.Disc!.MainStatKey, "slot 1 HP -> flat hp");
        AssertEqual(0, noisyValue.Disc!.Level, "Lv.00/15 -> level 0");
        AssertEqual(3, noisyValue.Disc!.Substats.Count, "level-0 panel substat count");

        // If the main stat value really is unreadable, the slot disambiguates the label but the
        // panel must still fail closed on the value.
        var badMainValue = DiscPanelInterpreter.Interpret(catalogs, ParsePanel(new Dictionary<string, string>
        {
            ["name"] = "Bloodwing Nocturne [1]",
            ["level"] = "Lv.00/15",
            ["mainStat"] = "HP",
            ["mainStatValue"] = "abc",
            ["subStat1"] = "ATK",
            ["subStatValue1"] = "3%",
            ["subStat2"] = "DEF",
            ["subStatValue2"] = "15",
            ["subStat3"] = "HP",
            ["subStatValue3"] = "3%",
            ["subStat4"] = "Set Effect",
            ["subStatValue4"] = "",
        }), "S");
        AssertTrue(!badMainValue.IsReadable, "unreadable main stat value stays unreadable");
        AssertContains(badMainValue.ProblemSummary, "main stat value", "main stat value problem");
        AssertTrue(!badMainValue.ProblemSummary.Contains("unknown main stat", StringComparison.OrdinalIgnoreCase),
            "slot disambiguates HP before value validation");

        // Conservative fuzzy set matching: one-edit OCR slips resolve, distant/unknown names do not.
        AssertEqual("BloodwingNocturne", DiscPanelInterpreter.ResolveSetKey(catalogs, "Bloodwingo Nocturne"), "fuzzy insertion");
        AssertEqual("WoodpeckerElectro", DiscPanelInterpreter.ResolveSetKey(catalogs, "Woodpecker Electra"), "fuzzy substitution");
        AssertEqual<string?>(null, DiscPanelInterpreter.ResolveSetKey(catalogs, "Totally Fake Set"), "far set stays unknown");
        AssertEqual<string?>(null, DiscPanelInterpreter.ResolveSetKey(catalogs, "Bloodwing Noc"), "shortened far set stays unknown");

        // Level-0 disc with three substats and the Set Effect heading in the fourth row.
        var level0 = DiscPanelInterpreter.Interpret(catalogs, ParsePanel(new Dictionary<string, string>
        {
            ["name"] = "Yunkui Tales [1]",
            ["level"] = "Lv. 0/15",
            ["mainStat"] = "HP",
            ["mainStatValue"] = "550",
            ["subStat1"] = "ATK",
            ["subStatValue1"] = "19",
            ["subStat2"] = "DEF",
            ["subStatValue2"] = "15",
            ["subStat3"] = "CRIT Rate",
            ["subStatValue3"] = "2.4%",
            ["subStat4"] = "et Effect",
            ["subStatValue4"] = "",
        }), "S");
        AssertTrue(level0.IsReadable, $"level-0 3-substat panel readable: {level0.ProblemSummary}");
        AssertEqual(3, level0.Disc!.Substats.Count, "level-0 substat count");

        // Equipment list title OCR drops the slot bracket entirely or keeps only the closing
        // bracket ("FeatheredFate", "FeatheredFate ]", "FeatheredFate 1]").
        var bareTitle = DiscPanelText.ParseTitle("FeatheredFate");
        AssertEqual("FeatheredFate", bareTitle.SetName, "bare title name");
        AssertEqual<int?>(null, bareTitle.Slot, "bare title has no slot");
        var strayCloseTitle = DiscPanelText.ParseTitle("FeatheredFate ]");
        AssertEqual("FeatheredFate", strayCloseTitle.SetName, "stray closing bracket title name");
        AssertEqual<int?>(null, strayCloseTitle.Slot, "stray closing bracket has no slot");
        var missingOpenTitle = DiscPanelText.ParseTitle("FeatheredFate 1]");
        AssertEqual("FeatheredFate", missingOpenTitle.SetName, "missing opening bracket title name");
        AssertEqual<int?>(1, missingOpenTitle.Slot, "missing opening bracket keeps slot");

        // The Equipment tab list is per-slot, so the selected slot disambiguates a title without
        // a readable bracket suffix (wrapped two-line title capture).
        var expectedSlotPanel = DiscPanelInterpreter.Interpret(catalogs, ParsePanel(new Dictionary<string, string>
        {
            ["name"] = "FeatheredFate ]",
            ["level"] = "Lv. 0/15",
            ["mainStat"] = "HP",
            ["mainStatValue"] = "550",
            ["subStat1"] = "DEF",
            ["subStatValue1"] = "15",
            ["subStat2"] = "HP",
            ["subStatValue2"] = "3%",
            ["subStat3"] = "PEN",
            ["subStatValue3"] = "9",
            ["subStat4"] = "Set Effect",
            ["subStatValue4"] = "",
        }), "S", expectedSlot: 1);
        AssertTrue(expectedSlotPanel.IsReadable, $"expected-slot panel readable: {expectedSlotPanel.ProblemSummary}");
        AssertEqual("FeatheredFate", expectedSlotPanel.Disc!.SetKey, "expected-slot set");
        AssertEqual("1", expectedSlotPanel.Disc!.SlotKey, "expected-slot slot");
        AssertEqual(3, expectedSlotPanel.Disc!.Substats.Count, "expected-slot substat count");
        var misreadSlot = DiscPanelInterpreter.Interpret(catalogs, ParsePanel(new Dictionary<string, string>
        {
            ["name"] = "Monument of the Star [1]",
            ["level"] = "Lv. 15/15",
            ["mainStat"] = "CRIT Rate",
            ["mainStatValue"] = "24%",
            ["subStat1"] = "ATK +1",
            ["subStatValue1"] = "38",
            ["subStat2"] = "DEF +2",
            ["subStatValue2"] = "14.4%",
            ["subStat3"] = "CRIT DMG +1",
            ["subStatValue3"] = "9.6%",
            ["subStat4"] = "ATK +1",
            ["subStatValue4"] = "6%",
        }), "S", expectedSlot: 4);
        AssertTrue(misreadSlot.IsReadable, $"expected slot stays authoritative: {misreadSlot.ProblemSummary}");
        AssertEqual("4", misreadSlot.Disc!.SlotKey, "clicked slot beats title OCR slot");

        // Real OCR slips from the Equipment capture: typo'd stat label, trailing period after the
        // orange upgrade counter, and stat-level percent flag disambiguation.
        AssertEqual("anomProf", DiscPanelInterpreter.ResolveStatKey(catalogs, "AnomaiyProtlclency", false, catalogs.SubStatKeys),
            "OCR typo stat label resolves");
        AssertEqual<string?>(null, DiscPanelInterpreter.ResolveStatKey(catalogs, "AnomaiyProtlclency", true, catalogs.SubStatKeys),
            "OCR typo cannot cross flat/percent");
        var noisyStats = DiscPanelInterpreter.Interpret(catalogs, ParsePanel(new Dictionary<string, string>
        {
            ["name"] = "Freedom Blues[1]",
            ["level"] = "Lv. 15/15",
            ["mainStat"] = "HP",
            ["mainStatValue"] = "2,200",
            ["subStat1"] = "AnomaiyProtlclency +1",
            ["subStatValue1"] = "18",
            ["subStat2"] = "CRIT Rate",
            ["subStatValue2"] = "2.4%",
            ["subStat3"] = "DEF +1",
            ["subStatValue3"] = "9.6%",
            ["subStat4"] = "CRIT DMG +2 .",
            ["subStatValue4"] = "14.4%",
        }), "S");
        AssertTrue(noisyStats.IsReadable, $"noisy substats readable: {noisyStats.ProblemSummary}");
        AssertEqual(4, noisyStats.Disc!.Substats.Count, "noisy substat count");
        AssertEqual("anomProf", noisyStats.Disc!.Substats[0].Key, "noisy stat1 key");
        AssertEqual(2, noisyStats.Disc!.Substats[0].Upgrades, "noisy stat1 rolls");
        AssertEqual("crit_dmg_", noisyStats.Disc!.Substats[3].Key, "noisy stat4 key");
        AssertEqual(3, noisyStats.Disc!.Substats[3].Upgrades, "trailing period after counter still parsed");

        // Fail-closed checks.
        var counterMismatch = DiscPanelInterpreter.Interpret(catalogs, ParsePanel(new Dictionary<string, string>
        {
            ["name"] = "Monument of the Star [1]",
            ["level"] = "Lv. 15/15",
            ["mainStat"] = "HP",
            ["mainStatValue"] = "2,200",
            ["subStat1"] = "ATK +1",
            ["subStatValue1"] = "57",
            ["subStat2"] = "DEF +2",
            ["subStatValue2"] = "14.4%",
            ["subStat3"] = "CRIT Rate",
            ["subStatValue3"] = "2.4%",
            ["subStat4"] = "ATK +1",
            ["subStatValue4"] = "6%",
        }), "S");
        AssertTrue(!counterMismatch.IsReadable, "counter mismatch rejected");
        AssertContains(counterMismatch.ProblemSummary, "shows +1", "counter mismatch problem");

        var unknownSet = DiscPanelInterpreter.Interpret(catalogs, ParsePanel(new Dictionary<string, string>
        {
            ["name"] = "Totally Fake Set [1]",
            ["level"] = "Lv. 15/15",
            ["mainStat"] = "HP",
            ["mainStatValue"] = "2,200",
            ["subStat1"] = "ATK +1",
            ["subStatValue1"] = "38",
            ["subStat2"] = "DEF +2",
            ["subStatValue2"] = "14.4%",
            ["subStat3"] = "CRIT Rate",
            ["subStatValue3"] = "2.4%",
            ["subStat4"] = "ATK +1",
            ["subStatValue4"] = "6%",
        }), "S");
        AssertContains(unknownSet.ProblemSummary, "unknown disc set", "unknown set problem");

        var badValue = DiscPanelInterpreter.Interpret(catalogs, ParsePanel(new Dictionary<string, string>
        {
            ["name"] = "Bloodwing Nocturne [1]",
            ["level"] = "Lv. 15/15",
            ["mainStat"] = "HP",
            ["mainStatValue"] = "2,200",
            ["subStat1"] = "PEN +3",
            ["subStatValue1"] = "10",
            ["subStat2"] = "CRIT DMG",
            ["subStatValue2"] = "4.8%",
            ["subStat3"] = "CRIT Rate",
            ["subStatValue3"] = "2.4%",
            ["subStat4"] = "ATK +2",
            ["subStatValue4"] = "57",
        }), "S");
        AssertTrue(!badValue.IsReadable, "invalid substat value rejected");
        AssertContains(badValue.ProblemSummary, "does not fit", "invalid roll value problem");

        var missingRarity = DiscPanelInterpreter.Interpret(catalogs, SamplePanel(), null);
        AssertTrue(!missingRarity.IsReadable, "missing rarity rejected");
        AssertContains(missingRarity.ProblemSummary, "rarity not recognised", "missing rarity problem");

        var mainEqualsSub = DiscPanelInterpreter.Interpret(catalogs, ParsePanel(new Dictionary<string, string>
        {
            ["name"] = "Monument of the Star [4]",
            ["level"] = "Lv. 15/15",
            ["mainStat"] = "CRIT Rate",
            ["mainStatValue"] = "24%",
            ["subStat1"] = "ATK +1",
            ["subStatValue1"] = "38",
            ["subStat2"] = "CRIT Rate",
            ["subStatValue2"] = "2.4%",
        }), "S");
        AssertContains(mainEqualsSub.ProblemSummary, "equals the main stat", "substat equals main stat");

        var wrongSlotMain = DiscPanelInterpreter.Interpret(catalogs, ParsePanel(new Dictionary<string, string>
        {
            ["name"] = "Monument of the Star [1]",
            ["level"] = "Lv. 15/15",
            ["mainStat"] = "CRIT Rate",
            ["mainStatValue"] = "24%",
            ["subStat1"] = "ATK +1",
            ["subStatValue1"] = "38",
            ["subStat2"] = "DEF +2",
            ["subStatValue2"] = "14.4%",
            ["subStat3"] = "CRIT DMG",
            ["subStatValue3"] = "4.8%",
            ["subStat4"] = "ATK +1",
            ["subStatValue4"] = "6%",
        }), "S");
        AssertContains(wrongSlotMain.ProblemSummary, "not valid for slot 1", "slot main stat check");
    }

    private static void TestFilterLayoutProfiles()
    {
        var profiles = ScanProfileFile.Load();
        var warehouse = profiles.ResolveRequired("warehouse-en-1920x1080");
        var agent = profiles.ResolveRequired("agent-en-1920x1080");

        var warehouseFilter = warehouse.Filter ?? throw new Exception("warehouse filter layout missing");
        var agentFilter = agent.Filter ?? throw new Exception("agent filter layout missing");
        AssertEqual(6, warehouseFilter.Drawer.PartitionPoints.Count, "warehouse has 6 partition points (reset layout)");
        AssertEqual(0, agentFilter.Drawer.PartitionPoints.Count, "agent drawer has no partition filters");
        AssertEqual(4, warehouseFilter.SetDialog.Columns, "set dialog columns");
        AssertEqual(3, warehouseFilter.SetDialog.VisibleRows, "set dialog visible rows");
        AssertEqual(8, warehouseFilter.SetDialog.TotalRows, "set dialog total rows (32 sets)");
        AssertEqual(148, warehouseFilter.Drawer.OpenPoint[0], "warehouse filter button X");
        AssertEqual(207, agentFilter.Drawer.OpenPoint[0], "agent filter button X");
        AssertTrue(agent.Rectangles.ContainsKey("agentGuidesButton"), "agent profile has Agent Guides detection area");
        AssertEqual(32, warehouseFilter.SetDialog.TotalRows * warehouseFilter.SetDialog.Columns, "set dialog holds 32 sets");
    }

    private static void TestFilterSetNameOcr(GameCatalogs catalogs)
    {
        var model = AppPaths.ModelFile;
        var dict = AppPaths.CharacterDictFile;
        var capture = Path.Combine(AppPaths.FindProjectDirectory(), "calibration", "captures", "20261222-094230-859-filter_sets_empty.png");
        if (!File.Exists(model) || !File.Exists(dict) || !File.Exists(capture))
        {
            Console.WriteLine("      (skipped: OCR model or capture missing)");
            return;
        }

        var profile = ScanProfileFile.Load().ResolveRequired("warehouse-en-1920x1080");
        var dialog = profile.Filter!.SetDialog;
        // This capture predates the tile layout change (count badges, names moved up), so this
        // test keeps the old name offset while the profile uses the current one.
        var nameOffset = new[] { 5, 104, 145, 141 };
        using var recognizer = new ZZZManager.Ocr.PaddleOcrRecognizer(model, dict, intraOpThreads: 1);
        using var bitmap = new Bitmap(capture);
        var found = new List<string>();
        for (var row = 0; row < dialog.VisibleRows; row++)
        {
            for (var column = 0; column < dialog.Columns; column++)
            {
                var left = dialog.FirstCellCenter[0] - dialog.CellWidth / 2 + (column * dialog.ColumnPitch);
                var top = dialog.FirstCellCenter[1] - dialog.CellHeight / 2 + (row * dialog.RowPitch);
                var nameRect = new Rectangle(
                    left + nameOffset[0],
                    top + nameOffset[1],
                    nameOffset[2] - nameOffset[0],
                    nameOffset[3] - nameOffset[1]);
                var bands = FilterProbe.FindTextLineBands(bitmap, profile, nameRect);
                var pixelRects = bands.Select(rect => FilterProbe.ScaleRect(profile, bitmap.Size, rect)).ToArray();
                var results = pixelRects.Length == 0
                    ? Array.Empty<ZZZManager.Ocr.OcrResult>()
                    : recognizer.Recognize(bitmap, pixelRects).ToArray();
                var text = string.Join(" ", results.Select(result => result.Text));
                var key = DriveDiscFilterMatcher.MatchSetName(catalogs, text);
                Console.WriteLine($"      r{row}c{column}: lines={bands.Count} text=\"{text}\" -> {key ?? "?"}");
                AssertTrue(key is not null, $"tile r{row}c{column} name OCR '{text}' resolved to a catalog set");
                found.Add(key!);
            }
        }

        AssertEqual(12, found.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "12 distinct sets on the first dialog page");

        // Drawer selected-set row text: "Monument of the Star - DEF  x 17".
        var rowCapture = Path.Combine(AppPaths.FindProjectDirectory(), "calibration", "captures", "20261222-093905-799-warehouse_filter_partition_set.png");
        if (File.Exists(rowCapture))
        {
            using var rowBitmap = new Bitmap(rowCapture);
            var rowRect = profile.Filter!.Drawer.SetSelectedRowsRect;
            var row = new Rectangle(rowRect[0], rowRect[1], rowRect[2] - rowRect[0], rowRect[3] - rowRect[1]);
            var pixelRow = FilterProbe.ScaleRect(profile, rowBitmap.Size, row);
            var rowText = recognizer.Recognize(rowBitmap, new[] { pixelRow }).First().Text;
            Console.WriteLine($"      drawer row text=\"{rowText}\"");
            AssertEqual("MonumentOfTheStar", DriveDiscFilterMatcher.MatchSetName(catalogs, rowText), "drawer selected row set name");
        }
    }

    private static void TestStateProbe(GameCatalogs catalogs)
    {
        _ = catalogs;
        var profile = ScanProfileFile.Load().ResolveRequired("warehouse-en-1920x1080");
        using var bitmap = new Bitmap(1920, 1080);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Black);
        }

        // Paint a gray (active) lock button, dark trash button and an orange S badge.
        using (var graphics = Graphics.FromImage(bitmap))
        {
            using var activeBrush = new SolidBrush(Color.FromArgb(140, 140, 140));
            using var rarityBrush = new SolidBrush(Color.FromArgb(242, 181, 22));
            graphics.FillRectangle(activeBrush, 1523 - 18, 838 - 18, 36, 36);
            graphics.FillEllipse(rarityBrush, 1433 - 18, 414 - 18, 36, 36);
        }

        var state = DiscStateProbe.Read(bitmap, profile);
        AssertEqual<bool?>(true, state.Locked, "active lock button -> locked");
        AssertEqual<bool?>(false, state.Discarded, "dark trash button -> not discarded");
        AssertEqual("S", state.Rarity, "orange badge -> rarity S");

        // Flip: dark lock, gray trash, magenta A badge.
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Black);
            using var activeBrush = new SolidBrush(Color.FromArgb(140, 140, 140));
            using var rarityBrush = new SolidBrush(Color.FromArgb(233, 0, 255));
            graphics.FillRectangle(activeBrush, 1444 - 18, 838 - 18, 36, 36);
            graphics.FillEllipse(rarityBrush, 1433 - 18, 414 - 18, 36, 36);
        }

        state = DiscStateProbe.Read(bitmap, profile);
        AssertEqual<bool?>(false, state.Locked, "dark lock button -> unlocked");
        AssertEqual<bool?>(true, state.Discarded, "active trash button -> discarded");
        AssertEqual("A", state.Rarity, "magenta badge -> rarity A");

        // Agent Equipment profile: a one-line title moves the level pill up by 33 px, and the
        // rarity badge next to it must be read at the shifted position ([637,231] -> y 198).
        var agentProfile = ScanProfileFile.Load().ResolveRequired("agent-en-1920x1080");
        using var agentBitmap = new Bitmap(1920, 1080);
        using (var graphics = Graphics.FromImage(agentBitmap))
        {
            graphics.Clear(Color.FromArgb(40, 40, 40));
            using var pillBrush = new SolidBrush(Color.FromArgb(4, 4, 4));
            graphics.FillRectangle(pillBrush, 640, 176, 270, 35);
            using var rarityBrush = new SolidBrush(Color.FromArgb(242, 181, 22));
            graphics.FillEllipse(rarityBrush, 637 - 18, 198 - 18, 36, 36);
        }

        state = DiscStateProbe.Read(agentBitmap, agentProfile);
        AssertEqual("S", state.Rarity, "agent one-line title -> shifted rarity badge");
    }

    private static void TestRowMotion()
    {
        static RowVisualSignature Sig(params short[] values) => RowVisualSignatureFactory.FromLuminance(values);
        var a = Sig(0, 0, 0, 0);
        var b = Sig(30, 30, 30, 30);
        var c = Sig(60, 60, 60, 60);
        var d = Sig(90, 90, 90, 90);
        var e = Sig(120, 120, 120, 120);
        var f = Sig(150, 150, 150, 150);

        var noMove = WarehouseRowMotion.Decide(new[] { a, b, c, d }, new[] { a, b, c, d });
        AssertEqual(RowShiftKind.NoMove, noMove.Kind, "unchanged grid -> end of list");
        AssertEqual<int?>(0, noMove.AcceptedRows, "no move rows");

        // Scrolled one row: new rows are old rows 1..3 followed by a new row.
        var oneRow = WarehouseRowMotion.Decide(new[] { a, b, c, d }, new[] { b, c, d, e });
        AssertEqual(RowShiftKind.OneRow, oneRow.Kind, "one row shift");
        AssertEqual<int?>(1, oneRow.AcceptedRows, "one row accepted");

        var twoRows = WarehouseRowMotion.Decide(new[] { a, b, c, d }, new[] { c, d, e, f });
        AssertEqual(RowShiftKind.TwoRows, twoRows.Kind, "two row shift");
        AssertEqual<int?>(2, twoRows.AcceptedRows, "two rows accepted");

        var mismatch = WarehouseRowMotion.Decide(new[] { a, b }, new[] { a, b, c });
        AssertEqual(RowShiftKind.Ambiguous, mismatch.Kind, "row count mismatch is ambiguous");
    }

    private static void TestWalkPlan()
    {
        // Top view of a 4-row grid: scan rows 1-3, never the bottom row 4.
        var top = WarehouseWalkPlan.VisibleRowsToScan(4, 0, 0, atTop: true, atBottom: false);
        AssertEqual("0,1,2", string.Join(",", top), "top view scans rows 1-3 only");

        // Small inventory fits the grid: both ends, so all 4 rows are safe.
        var single = WarehouseWalkPlan.VisibleRowsToScan(4, 0, 0, atTop: true, atBottom: true);
        AssertEqual("0,1,2,3", string.Join(",", single), "top and bottom at once scans all rows");

        // Middle view after scrolling two rows: only visible rows 2 and 3 (global rows 3 and 4).
        var middle = WarehouseWalkPlan.VisibleRowsToScan(4, 2, 3, atTop: false, atBottom: false);
        AssertEqual("1,2", string.Join(",", middle), "middle view scans rows 2-3 only");

        // Middle view where the inner row 2 was already scanned: only row 3 remains.
        var partial = WarehouseWalkPlan.VisibleRowsToScan(4, 3, 5, atTop: false, atBottom: false);
        AssertEqual("2", string.Join(",", partial), "already-read rows are skipped");

        // Bottom view: row 4 becomes safe, row 1 still is not.
        var bottom = WarehouseWalkPlan.VisibleRowsToScan(4, 5, 6, atTop: false, atBottom: true);
        AssertEqual("1,2,3", string.Join(",", bottom), "bottom view scans rows 2-4");
        var bottomEnd = WarehouseWalkPlan.VisibleRowsToScan(4, 6, 9, atTop: false, atBottom: true, totalRows: 10);
        AssertEqual("3", string.Join(",", bottomEnd), "bottom view scans only the last unscanned row");

        // Rows past the inventory total are not scanned.
        var clipped = WarehouseWalkPlan.VisibleRowsToScan(4, 2, 3, atTop: false, atBottom: true, totalRows: 5);
        AssertEqual("1,2", string.Join(",", clipped), "rows past the inventory total are skipped");

        AssertEqual(3, WarehouseWalkPlan.TotalRows(19, 9), "19 discs on 9 columns -> 3 rows");
        AssertEqual(0, WarehouseWalkPlan.TotalRows(0, 9), "empty inventory -> 0 rows");
        AssertTrue(WarehouseWalkPlan.IsAtBottom(1, 4, 5), "first row 1 with 4 visible rows shows the last row");
        AssertTrue(!WarehouseWalkPlan.IsAtBottom(0, 4, 6), "top view of 6 rows is not at the bottom");

        static RowShiftDecision Shift(RowShiftKind kind, string reason = "test") =>
            new(kind, kind == RowShiftKind.TwoRows ? 2 : kind == RowShiftKind.OneRow ? 1 : 0, 0, 0, reason);

        var noMove = WarehouseWalkPlan.ResolveScroll(Shift(RowShiftKind.NoMove), null);
        AssertEqual(WalkScrollKind.NoMove, noMove.Kind, "no move stays no move");
        AssertEqual(true, noMove.BottomReached, "no move means list bottom");

        var twoInOne = WarehouseWalkPlan.ResolveScroll(Shift(RowShiftKind.TwoRows), null);
        AssertEqual(WalkScrollKind.Moved, twoInOne.Kind, "one two-row notch moves");
        AssertEqual(2, twoInOne.ShiftRows, "two-row notch shift");
        AssertEqual(false, twoInOne.BottomReached, "two-row notch is not the bottom");

        AssertTrue(WarehouseWalkPlan.NeedsSecondNotch(Shift(RowShiftKind.OneRow)), "one-row notch needs a second notch");
        AssertTrue(!WarehouseWalkPlan.NeedsSecondNotch(Shift(RowShiftKind.TwoRows)), "two-row notch needs no second notch");

        var twoNotches = WarehouseWalkPlan.ResolveScroll(Shift(RowShiftKind.OneRow), Shift(RowShiftKind.OneRow));
        AssertEqual(WalkScrollKind.Moved, twoNotches.Kind, "two one-row notches move");
        AssertEqual(2, twoNotches.ShiftRows, "two one-row notches move two rows");
        AssertEqual(false, twoNotches.BottomReached, "two one-row notches are not the bottom");

        var oneThenEnd = WarehouseWalkPlan.ResolveScroll(Shift(RowShiftKind.OneRow), Shift(RowShiftKind.NoMove));
        AssertEqual(WalkScrollKind.Moved, oneThenEnd.Kind, "one row then no move is a move");
        AssertEqual(1, oneThenEnd.ShiftRows, "one row then no move shifts one row");
        AssertEqual(true, oneThenEnd.BottomReached, "one row then no move reaches the bottom");

        var overrun = WarehouseWalkPlan.ResolveScroll(Shift(RowShiftKind.OneRow), Shift(RowShiftKind.TwoRows));
        AssertEqual(WalkScrollKind.Ambiguous, overrun.Kind, "three rows of shift is ambiguous");

        var ambiguous = WarehouseWalkPlan.ResolveScroll(Shift(RowShiftKind.Ambiguous), null);
        AssertEqual(WalkScrollKind.Ambiguous, ambiguous.Kind, "ambiguous notch stays ambiguous");

        // Final coverage validation used by the scanner before reporting completeness.
        AssertTrue(WarehouseWalkPlan.CoversInventory(new[] { 0, 1, 2 }, 3), "complete inventory indices");
        AssertTrue(!WarehouseWalkPlan.CoversInventory(new[] { 0, 1, 1 }, 3), "duplicate index rejected");
        AssertTrue(!WarehouseWalkPlan.CoversInventory(new[] { 0, 1 }, 3), "missing index rejected");
        AssertTrue(!WarehouseWalkPlan.CoversInventory(new[] { -1, 0, 1 }, 3), "negative index rejected");
        AssertTrue(!WarehouseWalkPlan.CoversInventory(new[] { 0, 1, 3 }, 3), "out-of-range index rejected");
        AssertTrue(WarehouseWalkPlan.CoversInventory(new[] { 0, 1, 2 }, null), "unique indices with unknown count");
        AssertTrue(!WarehouseWalkPlan.CoversInventory(new[] { 0, 1, 1 }, null), "duplicate with unknown count");
        AssertTrue(WarehouseWalkPlan.CoversInventory(Array.Empty<int>(), 0), "empty inventory");
        AssertTrue(!WarehouseWalkPlan.CoversInventory(Array.Empty<int>(), 1), "empty scan cannot cover non-empty inventory");
    }

    private static void TestScrollbarProbeAndMotion()
    {
        var profile = ScanProfileFile.Load().ResolveRequired("warehouse-en-1920x1080");

        // Synthetic 1920x1080 frame: dark layout, arrow marks outside the track window, one light
        // gray thumb in the strip. The probe must ignore the arrows and measure the thumb height.
        using (var frame = new Bitmap(1920, 1080))
        {
            using (var graphics = Graphics.FromImage(frame))
            {
                graphics.Clear(Color.Black);
                using var arrowBrush = new SolidBrush(Color.FromArgb(200, 200, 200));
                using var thumbBrush = new SolidBrush(Color.FromArgb(128, 128, 128));
                graphics.FillRectangle(arrowBrush, 1362, 224, 10, 6);
                graphics.FillRectangle(arrowBrush, 1362, 874, 10, 6);
                graphics.FillRectangle(thumbBrush, 1362, 400, 10, 300);
            }

            AssertTrue(WarehouseScrollbarProbe.TryRead(frame, profile, out var thumb, out var error), $"synthetic thumb detected ({error})");
            AssertTrue(Math.Abs(thumb.Top - 399.5) < 2, $"thumb top {thumb.Top:F2}");
            AssertTrue(Math.Abs(thumb.Bottom - 699.5) < 2, $"thumb bottom {thumb.Bottom:F2}");
            AssertTrue(Math.Abs(thumb.Height - 300) < 2, $"thumb height {thumb.Height:F2}");
            AssertTrue(WarehouseScrollMotion.IsAtTop(new WarehouseScrollbarThumb(238, 603), 242), "top thumb is at top");
            AssertTrue(!WarehouseScrollMotion.IsAtTop(thumb, 242), "middle thumb is not at top");

            // Capturing only the scrollbar track strip must produce the same measurement.
            AssertTrue(WarehouseScrollbarProbe.TryGetTrackPixelRect(profile, frame.Size, out var trackRect), "track strip rect available");
            AssertTrue(trackRect.Width <= 20 && trackRect.Height < frame.Height, $"track strip is narrow ({trackRect.Width}x{trackRect.Height})");
            using (var crop = frame.Clone(trackRect, frame.PixelFormat))
            using (var probe = new ProbeFrame(crop, trackRect, frame.Size, profile.StandardScreen))
            {
                AssertTrue(WarehouseScrollbarProbe.TryRead(probe, profile, out var croppedThumb, out var croppedError), $"cropped thumb detected ({croppedError})");
                AssertTrue(
                    Math.Abs(croppedThumb.Top - thumb.Top) < 0.01 && Math.Abs(croppedThumb.Bottom - thumb.Bottom) < 0.01,
                    $"cropped thumb equals full-frame thumb ({croppedThumb.Top:F2}/{croppedThumb.Bottom:F2})");
            }
        }

        using (var empty = new Bitmap(1920, 1080))
        {
            using (var graphics = Graphics.FromImage(empty))
            {
                graphics.Clear(Color.Black);
            }

            AssertTrue(!WarehouseScrollbarProbe.TryRead(empty, profile, out _, out var missingError), "missing thumb rejected");
            AssertContains(missingError, "not detected", "missing thumb reason");
        }

        using (var split = new Bitmap(1920, 1080))
        {
            using (var graphics = Graphics.FromImage(split))
            {
                graphics.Clear(Color.Black);
                using var thumbBrush = new SolidBrush(Color.FromArgb(128, 128, 128));
                graphics.FillRectangle(thumbBrush, 1362, 350, 10, 50);
                graphics.FillRectangle(thumbBrush, 1362, 500, 10, 50);
            }

            AssertTrue(!WarehouseScrollbarProbe.TryRead(split, profile, out _, out var splitError), "multiple runs rejected");
            AssertContains(splitError, "multiple bright runs", "multiple runs reason");
        }

        // Measured 57-disc (7 rows, 4 visible) captures: top, one row down, two rows down.
        var captures = Path.Combine(AppPaths.FindProjectDirectory(), "calibration", "captures");
        var topPath = Path.Combine(captures, "20261221-110104-346-warehouse_selected_unlocked.png");
        var onePath = Path.Combine(captures, "20261221-110038-385-warehouse_selected_unlocked.png");
        var twoPath = Path.Combine(captures, "20261221-111532-824-warehouse_selected_unlocked.png");
        if (File.Exists(topPath) && File.Exists(onePath) && File.Exists(twoPath))
        {
            using var topFrame = new Bitmap(topPath);
            using var oneFrame = new Bitmap(onePath);
            using var twoFrame = new Bitmap(twoPath);
            AssertTrue(WarehouseScrollbarProbe.TryRead(topFrame, profile, out var topThumb, out var topError), $"top capture thumb ({topError})");
            AssertTrue(WarehouseScrollbarProbe.TryRead(oneFrame, profile, out var oneThumb, out var oneError), $"1-row capture thumb ({oneError})");
            AssertTrue(WarehouseScrollbarProbe.TryRead(twoFrame, profile, out var twoThumb, out var twoError), $"2-row capture thumb ({twoError})");

            AssertTrue(Math.Abs(topThumb.Top - 238) < 3, $"capture top thumb top {topThumb.Top:F2}");
            AssertTrue(Math.Abs(topThumb.Bottom - 602) < 3, $"capture top thumb bottom {topThumb.Bottom:F2}");
            AssertEqual(RowShiftKind.OneRow, WarehouseScrollMotion.DecideShift(topThumb, oneThumb, 4).Kind, "capture top -> 1 row");
            AssertEqual(RowShiftKind.OneRow, WarehouseScrollMotion.DecideShift(oneThumb, twoThumb, 4).Kind, "capture 1 -> 2 rows");
            AssertEqual(RowShiftKind.TwoRows, WarehouseScrollMotion.DecideShift(topThumb, twoThumb, 4).Kind, "capture top -> 2 rows");
            AssertTrue(WarehouseScrollMotion.IsAtTop(topThumb, 242), "capture top thumb is at top");
            AssertTrue(!WarehouseScrollMotion.IsAtTop(oneThumb, 242), "capture 1-row thumb is not at top");
        }

        // Real large-inventory capture (short ~12px thumb) must still be measurable.
        var largePath = Path.Combine(captures, "20261220-202119-400-warehouse_selected_unlocked.png");
        if (File.Exists(largePath))
        {
            using var largeFrame = new Bitmap(largePath);
            AssertTrue(WarehouseScrollbarProbe.TryRead(largeFrame, profile, out var largeThumb, out var largeError), $"large inventory thumb ({largeError})");
            AssertTrue(largeThumb.Height > 4 && largeThumb.Height < 30, $"large inventory thumb height {largeThumb.Height:F2}");
        }

        // Agent Equipment list scrollbar: top/middle/bottom captures; the track window must
        // exclude the arrow marks at y≈133–138 / 941–946 so exactly the thumb run is found.
        var agentProfile = ScanProfileFile.Load().ResolveRequired("agent-en-1920x1080");
        var agentPaths = new[]
        {
            Path.Combine(captures, "20261221-151227-797-equipment_disc_grid_top.png"),
            Path.Combine(captures, "20261221-151255-077-equipment_disc_grid_middle.png"),
            Path.Combine(captures, "20261221-151235-830-equipment_disc_grid_bottom.png"),
        };
        if (agentPaths.All(File.Exists))
        {
            using var agentTopFrame = new Bitmap(agentPaths[0]);
            using var agentMiddleFrame = new Bitmap(agentPaths[1]);
            using var agentBottomFrame = new Bitmap(agentPaths[2]);
            AssertTrue(WarehouseScrollbarProbe.TryRead(agentTopFrame, agentProfile, out var agentTopThumb, out var agentTopError), $"agent top capture thumb ({agentTopError})");
            AssertTrue(WarehouseScrollbarProbe.TryRead(agentMiddleFrame, agentProfile, out var agentMiddleThumb, out var agentMiddleError), $"agent middle capture thumb ({agentMiddleError})");
            AssertTrue(WarehouseScrollbarProbe.TryRead(agentBottomFrame, agentProfile, out var agentBottomThumb, out var agentBottomError), $"agent bottom capture thumb ({agentBottomError})");
            AssertTrue(WarehouseScrollMotion.IsAtTop(agentTopThumb, agentProfile.Points["scrollBarTop"][1]), "agent top thumb is at top");
            AssertTrue(agentBottomThumb.Bottom > 920, $"agent bottom thumb bottom {agentBottomThumb.Bottom:F2}");
            AssertTrue(Math.Abs(agentMiddleThumb.Height - agentTopThumb.Height) < 4, $"agent thumb height stable {agentTopThumb.Height:F2}/{agentMiddleThumb.Height:F2}");
        }

        // Motion decisions from measured scales: 1 row ~88px at 57 discs, ~3px at ~2000 discs.
        var before = new WarehouseScrollbarThumb(238, 603);
        AssertEqual(RowShiftKind.OneRow, WarehouseScrollMotion.DecideShift(before, new WarehouseScrollbarThumb(326, 691), 4).Kind, "57 discs: 88px one row");
        AssertEqual(RowShiftKind.TwoRows, WarehouseScrollMotion.DecideShift(before, new WarehouseScrollbarThumb(413, 778), 4).Kind, "57 discs: 175px two rows");
        AssertEqual(RowShiftKind.NoMove, WarehouseScrollMotion.DecideShift(before, new WarehouseScrollbarThumb(238.2, 603.2), 4).Kind, "subpixel settle is no move");
        AssertEqual(RowShiftKind.Ambiguous, WarehouseScrollMotion.DecideShift(before, new WarehouseScrollbarThumb(283.6, 648.6), 4).Kind, "half row is ambiguous");
        AssertEqual(RowShiftKind.Ambiguous, WarehouseScrollMotion.DecideShift(before, new WarehouseScrollbarThumb(150, 515), 4).Kind, "upward move while scrolling down is ambiguous");
        AssertEqual(RowShiftKind.Ambiguous, WarehouseScrollMotion.DecideShift(before, new WarehouseScrollbarThumb(326, 791), 4).Kind, "thumb height jump is ambiguous");

        var large = new WarehouseScrollbarThumb(238, 250);
        AssertEqual(RowShiftKind.OneRow, WarehouseScrollMotion.DecideShift(large, new WarehouseScrollbarThumb(241, 253), 4).Kind, "large inventory: 3px one row");
        AssertEqual(RowShiftKind.TwoRows, WarehouseScrollMotion.DecideShift(large, new WarehouseScrollbarThumb(244, 256), 4).Kind, "large inventory: 6px two rows");
        AssertEqual(RowShiftKind.NoMove, WarehouseScrollMotion.DecideShift(large, new WarehouseScrollbarThumb(238.5, 250.5), 4).Kind, "large inventory: subpixel noise is no move");
        AssertEqual(RowShiftKind.Ambiguous, WarehouseScrollMotion.DecideShift(large, new WarehouseScrollbarThumb(239.5, 251.5), 4).Kind, "large inventory: half row is ambiguous");
        AssertEqual(RowShiftKind.Ambiguous, WarehouseScrollMotion.DecideShift(large, new WarehouseScrollbarThumb(238, 250), 0).Kind, "invalid visible row count is ambiguous");
        AssertEqual(RowShiftKind.Ambiguous, WarehouseScrollMotion.DecideShift(new WarehouseScrollbarThumb(238, 239), new WarehouseScrollbarThumb(238, 239.2), 4).Kind, "too-small thumb is ambiguous");
        AssertEqual(RowShiftKind.OneRow, WarehouseScrollMotion.DecideShiftUp(new WarehouseScrollbarThumb(326, 691), new WarehouseScrollbarThumb(238, 603), 4).Kind, "57 discs: one row up");
        AssertEqual(RowShiftKind.TwoRows, WarehouseScrollMotion.DecideShiftUp(new WarehouseScrollbarThumb(413, 778), new WarehouseScrollbarThumb(238, 603), 4).Kind, "57 discs: two rows up");
        AssertEqual(RowShiftKind.NoMove, WarehouseScrollMotion.DecideShiftUp(new WarehouseScrollbarThumb(238.2, 603.2), new WarehouseScrollbarThumb(238, 603), 4).Kind, "subpixel settle up is no move");
        AssertEqual(RowShiftKind.Ambiguous, WarehouseScrollMotion.DecideShiftUp(new WarehouseScrollbarThumb(326, 691), new WarehouseScrollbarThumb(283.6, 648.6), 4).Kind, "half row up is ambiguous");
        AssertEqual(RowShiftKind.Ambiguous, WarehouseScrollMotion.DecideShiftUp(new WarehouseScrollbarThumb(238, 603), new WarehouseScrollbarThumb(326, 691), 4).Kind, "downward move while scrolling up is ambiguous");
    }

    private static void TestPanelChangeProbe()
    {
        var probeRect = new Rectangle(100, 100, 200, 120);

        using var baseline = new Bitmap(400, 320);
        using var same = new Bitmap(400, 320);
        using var changed = new Bitmap(400, 320);
        using var tinyNoise = new Bitmap(400, 320);
        using (var graphics = Graphics.FromImage(baseline))
        {
            graphics.Clear(Color.FromArgb(16, 16, 16));
            using var brush = new SolidBrush(Color.FromArgb(230, 230, 230));
            graphics.FillRectangle(brush, 150, 140, 4, 20);
        }

        using (var graphics = Graphics.FromImage(same))
        {
            graphics.Clear(Color.FromArgb(16, 16, 16));
            using var brush = new SolidBrush(Color.FromArgb(230, 230, 230));
            graphics.FillRectangle(brush, 150, 140, 4, 20);
        }

        using (var graphics = Graphics.FromImage(changed))
        {
            graphics.Clear(Color.FromArgb(16, 16, 16));
            using var brush = new SolidBrush(Color.FromArgb(230, 230, 230));
            graphics.FillRectangle(brush, 150, 140, 4, 20);
            graphics.FillRectangle(brush, 150, 140, 12, 4);
            graphics.FillRectangle(brush, 150, 156, 12, 4);
        }

        using (var graphics = Graphics.FromImage(tinyNoise))
        {
            graphics.Clear(Color.FromArgb(16, 16, 16));
            using var brush = new SolidBrush(Color.FromArgb(230, 230, 230));
            graphics.FillRectangle(brush, 150, 140, 4, 20);
        }

        tinyNoise.SetPixel(110, 110, Color.White);
        tinyNoise.SetPixel(120, 110, Color.White);
        tinyNoise.SetPixel(130, 110, Color.White);

        var baselineSignature = WarehousePanelChangeProbe.Capture(baseline, probeRect);
        var sameDifference = WarehousePanelChangeProbe.Compare(
            baselineSignature, WarehousePanelChangeProbe.Capture(same, probeRect));
        AssertTrue(!sameDifference.Changed, "identical panel stays unchanged");
        AssertEqual(0, sameDifference.ChangedSamples, "identical panel has no changed samples");

        var changedDifference = WarehousePanelChangeProbe.Compare(
            baselineSignature, WarehousePanelChangeProbe.Capture(changed, probeRect));
        AssertTrue(changedDifference.Changed, $"glyph change detected ({changedDifference.ChangedSamples} samples)");
        AssertTrue(changedDifference.ChangedSamples >= WarehousePanelChangeProbe.MinimumChangedSamples,
            $"glyph change sample count {changedDifference.ChangedSamples}");

        var noiseDifference = WarehousePanelChangeProbe.Compare(
            baselineSignature, WarehousePanelChangeProbe.Capture(tinyNoise, probeRect));
        AssertTrue(!noiseDifference.Changed, $"tiny noise ignored ({noiseDifference.ChangedSamples} samples)");

        // Real captures of two different selected discs: the detail panels differ.
        var captures = Path.Combine(AppPaths.FindProjectDirectory(), "calibration", "captures");
        var firstPath = Path.Combine(captures, "20261221-114151-829-warehouse_selected_unlocked.png");
        var secondPath = Path.Combine(captures, "20261221-114212-213-warehouse_selected_unlocked.png");
        if (File.Exists(firstPath) && File.Exists(secondPath))
        {
            var profile = ScanProfileFile.Load().ResolveRequired("warehouse-en-1920x1080");
            var raw = profile.Rectangles["panelChangeProbeRect"];
            var rect = Rectangle.FromLTRB(raw[0], raw[1], raw[2], raw[3]);
            using var first = new Bitmap(firstPath);
            using var second = new Bitmap(secondPath);
            var firstSignature = WarehousePanelChangeProbe.Capture(first, rect);
            var secondSignature = WarehousePanelChangeProbe.Capture(second, rect);
            AssertTrue(!WarehousePanelChangeProbe.Compare(firstSignature, firstSignature).Changed,
                "real panel compared with itself is unchanged");
            var realChange = WarehousePanelChangeProbe.Compare(firstSignature, secondSignature);
            AssertTrue(realChange.Changed,
                $"real panel change detected ({realChange.ChangedSamples}/{realChange.TotalSamples} samples)");
            AssertTrue(realChange.ChangedSamples > WarehousePanelChangeProbe.MinimumChangedSamples,
                $"real panel change has {realChange.ChangedSamples} changed samples");
        }
    }

    private static void TestWalkCoverage()
    {
        var profile = ScanProfileFile.Load().ResolveRequired("warehouse-en-1920x1080");
        var visibleRows = Math.Max(1, profile.VisibleRows);
        var columns = Math.Max(1, profile.VisibleColumns);
        const double trackTop = 238.0;
        const double trackLength = 628.0;

        var counts = new List<int>
        {
            1, 2, 3, 8, 9, 10, 17, 18, 19, 27, 36, 37, 45, 46, 53, 57, 58,
            100, 1000, 1961, 2000, 2999, 3000,
        };

        var scrollModels = new (string Name, int FastEventRows)[]
        {
            ("two-notch event moves two rows", 2),
            ("two-notch event clamped to one row", 1),
        };
        foreach (var model in scrollModels)
        {
            foreach (var inventory in counts)
            {
                var totalRows = WarehouseWalkPlan.TotalRows(inventory, columns);
                var maxFirstRow = Math.Max(0, totalRows - visibleRows);

                WarehouseScrollbarThumb ThumbAt(int firstRow)
                {
                    var thumbHeight = totalRows <= 0
                        ? trackLength
                        : trackLength * Math.Min(visibleRows, totalRows) / totalRows;
                    var top = maxFirstRow == 0
                        ? trackTop
                        : trackTop + ((trackLength - thumbHeight) * firstRow / maxFirstRow);
                    return new WarehouseScrollbarThumb(top, top + thumbHeight);
                }

                // Simulates the fast-path two-notch wheel event followed, when that event moved
                // only one row, by a single fallback notch. In both models the thumb is clamped
                // at the list end. ResolveScroll decides whether the page moved 0/1/2 rows.
                WalkScrollOutcome ScrollDownFrom(int firstRow)
                {
                    var before = ThumbAt(firstRow);
                    var rowAfterFast = Math.Min(firstRow + model.FastEventRows, maxFirstRow);
                    var afterFast = ThumbAt(rowAfterFast);
                    var first = WarehouseScrollMotion.DecideShift(before, afterFast, visibleRows);
                    RowShiftDecision? second = null;
                    if (WarehouseWalkPlan.NeedsSecondNotch(first))
                    {
                        var rowAfterSecond = Math.Min(rowAfterFast + 1, maxFirstRow);
                        second = WarehouseScrollMotion.DecideShift(afterFast, ThumbAt(rowAfterSecond), visibleRows);
                    }

                    return WarehouseWalkPlan.ResolveScroll(first, second);
                }

                var scanned = new List<int>();
                var firstRowIndex = 0;
                var nextRowIndex = 0;
                var bottomReached = false;
                while (true)
                {
                    var atTop = firstRowIndex == 0;
                    var atBottom = bottomReached
                        || (totalRows > 0 && WarehouseWalkPlan.IsAtBottom(firstRowIndex, visibleRows, totalRows));
                    var rowsToScan = WarehouseWalkPlan.VisibleRowsToScan(
                        visibleRows,
                        firstRowIndex,
                        nextRowIndex,
                        atTop,
                        atBottom,
                        totalRows);
                    foreach (var visibleRow in rowsToScan)
                    {
                        AssertTrue(
                            atTop || visibleRow != 0,
                            $"inventory {inventory}: top edge row clicked while list is not at top (first row {firstRowIndex})");
                        AssertTrue(
                            atBottom || visibleRow != visibleRows - 1,
                            $"inventory {inventory}: bottom edge row clicked while list is not at bottom (first row {firstRowIndex})");
                        var globalRow = firstRowIndex + visibleRow;
                        for (var column = 0; column < columns; column++)
                        {
                            var index = (globalRow * columns) + column;
                            if (index >= inventory)
                            {
                                break;
                            }

                            scanned.Add(index);
                        }

                        nextRowIndex = Math.Max(nextRowIndex, globalRow + 1);
                    }

                    if (totalRows > 0 && nextRowIndex >= totalRows)
                    {
                        break;
                    }

                    if (bottomReached)
                    {
                        break;
                    }

                    var outcome = ScrollDownFrom(firstRowIndex);
                    AssertTrue(
                        !outcome.Ambiguous,
                        $"inventory {inventory}, {model.Name}: unexpected ambiguous scroll at first row {firstRowIndex} ({outcome.Reason})");
                    if (outcome.Moved)
                    {
                        var nextFirstRow = firstRowIndex + outcome.ShiftRows;
                        AssertTrue(
                            nextFirstRow <= maxFirstRow,
                            $"inventory {inventory}, {model.Name}: scroll past end ({nextFirstRow} > {maxFirstRow})");
                        firstRowIndex = nextFirstRow;
                        bottomReached = outcome.BottomReached;
                        continue;
                    }

                    bottomReached = true;
                }

                AssertTrue(
                    WarehouseWalkPlan.CoversInventory(scanned, inventory),
                    $"inventory {inventory}, {model.Name}: expected every index exactly once, read {scanned.Count} ({scanned.Distinct().Count()} distinct)");
                AssertEqual(inventory, scanned.Count, $"inventory {inventory}, {model.Name}: tile count");
                AssertEqual(inventory, scanned.Distinct().Count(), $"inventory {inventory}, {model.Name}: distinct tile count");
            }
        }
    }

    private static void TestZodModels(GameCatalogs catalogs)
    {
        _ = catalogs;
        const string json = """
            {
              "format": "ZOD",
              "version": 1,
              "source": "ZZZ Packet Capture",
              "characters": null,
              "discs": [
                {
                  "setKey": "WoodpeckerElectro",
                  "slotKey": "4",
                  "level": 15,
                  "rarity": "S",
                  "mainStatKey": "crit_",
                  "location": "Ellen",
                  "lock": true,
                  "trash": false,
                  "substats": [
                    { "key": "crit_dmg_", "upgrades": 2 },
                    { "key": "atk_", "upgrades": 2 },
                    { "key": "", "upgrades": 0 },
                    { "key": "", "upgrades": 0 }
                  ],
                  "uid": 1234
                }
              ],
              "wengines": null,
              "materials": {
                "dennies": 12762676,
                "moldedPlatingAgent": 343,
                "crystallizedPlatingAgent": 133,
                "etherPlatingAgent": 298
              }
            }
            """;
        var snapshot = ZodSnapshot.Parse(json);
        AssertTrue(snapshot is not null, "snapshot parsed");
        AssertTrue(snapshot!.Characters is null, "null characters stay null");
        var dtos = snapshot.ToDiscDtos();
        AssertEqual(1, dtos.Count, "disc count");
        AssertEqual("zod-1234", dtos[0].Id, "id from uid");
        AssertEqual("WoodpeckerElectro", dtos[0].SetKey, "set key");
        AssertEqual("Ellen", dtos[0].Location, "location");
        AssertEqual(true, dtos[0].Lock, "lock flag");
        AssertEqual(2, dtos[0].Substats!.Count, "empty substat padding dropped");
        AssertEqual(2, dtos[0].Substats![0].Upgrades, "upgrades kept");

        var context = ZodInventoryContext.FromSnapshot(snapshot, new DateTime(2026, 12, 21, 8, 0, 0));
        AssertEqual(1, context.Discs.Count, "context disc count");
        AssertEqual<string?>(null, context.PlayerUid, "context without player uid");
        AssertEqual(1, context.CountBySet("WoodpeckerElectro"), "count by set");
        AssertEqual(1, context.CountLocked(), "count locked");
        AssertEqual<long?>(12762676, context.Materials?.Dennies, "live feed dennies");
        AssertEqual<long?>(343, context.Materials?.MoldedPlatingAgent, "live feed molded plating agent");
        AssertEqual<long?>(133, context.Materials?.DriveDiscExpOwned(1), "live feed crystallized plating agent");
        AssertEqual<long?>(298, context.Materials?.EtherPlatingAgent, "live feed ether plating agent");
        AssertEqual(0, ZodInventoryContext.Empty.Discs.Count, "empty context");
        AssertTrue(ZodInventoryContext.Empty.Materials is null, "empty context has no materials");

        var noDiscs = ZodSnapshot.Parse("{\"format\":\"ZOD\",\"version\":1,\"discs\":null,\"characters\":null}");
        AssertTrue(noDiscs is not null, "snapshot with null categories parsed");
        AssertEqual(0, noDiscs!.ToDiscDtos().Count, "null discs -> empty list");
        AssertTrue(ZodSnapshot.Parse("not json") is null, "invalid json rejected");
        AssertTrue(ZodSnapshot.Parse("{\"format\":\"OTHER\"}") is null, "non-ZOD format rejected");
    }

    private static ScannedDisc ScannedEntry(DiscDto dto, int index, bool locked = false, bool discarded = false)
    {
        var observation = new ObservedDisc(
            dto.SetKey,
            dto.SlotKey,
            dto.Rarity,
            dto.Level,
            dto.MainStatKey,
            (dto.Substats ?? new()).Select(s => new ObservedSubstat(s.Key!, s.Upgrades, s.Value)).ToList(),
            dto.Location ?? string.Empty,
            locked,
            discarded);
        return new ScannedDisc(index, 0, index, observation, dto.Rarity, locked, discarded, Array.Empty<string>(), dto.SetKey, "raw");
    }

    private static ScannedDisc UnreadableEntry(int index)
    {
        return new ScannedDisc(index, 1, index, null, string.Empty, null, null, new[] { "ocr failed" }, "?", "raw");
    }

    private static void TestWarehouseVerifier(GameCatalogs catalogs)
    {
        _ = catalogs;
        var dto = MakeDisc("v1");
        WarehouseScanReport Report(params ScannedDisc[] entries) =>
            new(WarehouseScanFailure.None, null, entries.Length, 3000, entries);
        JobInstruction Instruction(string id, JobAction action, DiscDto disc, string location = "") =>
            new(id, action, disc, location);

        // Lock: observed unlocked -> verify-only would press T; observed locked -> already_correct.
        var unlockedReport = Report(ScannedEntry(dto, 0, locked: false));
        var wouldLock = WarehouseVerifier.Evaluate(unlockedReport, Instruction("v1", JobAction.Lock, dto));
        AssertEqual(InstructionOutcome.UiError, wouldLock.Outcome, "unlocked lock is verify-only ui_error");
        AssertContains(wouldLock.Message ?? "", "would press T", "lock key hint");
        AssertContains(wouldLock.Message ?? "", "no key was sent", "no input note");

        var dryRun = WarehouseVerifier.Evaluate(unlockedReport, Instruction("v1", JobAction.Lock, dto), dryRun: true);
        AssertEqual(InstructionOutcome.UiError, dryRun.Outcome, "dry run lock is ui_error");
        AssertContains(dryRun.Message ?? "", "Dry run", "dry run prefix");

        var lockedReport = Report(ScannedEntry(dto, 0, locked: true));
        AssertEqual(InstructionOutcome.AlreadyCorrect,
            WarehouseVerifier.Evaluate(lockedReport, Instruction("v1", JobAction.Lock, dto)).Outcome, "already locked");
        var wouldUnlock = WarehouseVerifier.Evaluate(lockedReport, Instruction("v1", JobAction.Unlock, dto));
        AssertEqual(InstructionOutcome.UiError, wouldUnlock.Outcome, "locked unlock would press T");
        AssertContains(wouldUnlock.Message ?? "", "would press T", "unlock key hint");
        AssertEqual(InstructionOutcome.AlreadyCorrect,
            WarehouseVerifier.Evaluate(unlockedReport, Instruction("v1", JobAction.Unlock, dto)).Outcome, "already unlocked");

        // Dismantle: unlocked/undiscarded -> would press R; locked -> refused; already marked -> already_correct.
        var wouldDismantle = WarehouseVerifier.Evaluate(unlockedReport, Instruction("v1", JobAction.Dismantle, dto));
        AssertEqual(InstructionOutcome.UiError, wouldDismantle.Outcome, "dismantle would press R");
        AssertContains(wouldDismantle.Message ?? "", "would press R", "dismantle key hint");
        var lockedDismantle = WarehouseVerifier.Evaluate(lockedReport, Instruction("v1", JobAction.Dismantle, dto));
        AssertEqual(InstructionOutcome.UiError, lockedDismantle.Outcome, "locked disc never dismantled");
        AssertContains(lockedDismantle.Message ?? "", "refusing", "locked dismantle message");
        var discardedReport = Report(ScannedEntry(dto, 0, discarded: true));
        AssertEqual(InstructionOutcome.AlreadyCorrect,
            WarehouseVerifier.Evaluate(discardedReport, Instruction("v1", JobAction.Dismantle, dto)).Outcome, "already discarded");

        // Not found vs OCR error when an unreadable tile exists.
        var other = MakeDisc("v1", mainStatKey: "atk_");
        var notFound = WarehouseVerifier.Evaluate(Report(ScannedEntry(other, 0)), Instruction("v1", JobAction.Lock, dto));
        AssertEqual(InstructionOutcome.NotFound, notFound.Outcome, "no match -> not_found");
        var ocrError = WarehouseVerifier.Evaluate(Report(ScannedEntry(other, 0), UnreadableEntry(1)), Instruction("v1", JobAction.Lock, dto));
        AssertEqual(InstructionOutcome.OcrError, ocrError.Outcome, "unreadable tile -> ocr_error");

        // Scan failures map to aborted / ui_error / ocr_error.
        AssertEqual(InstructionOutcome.Aborted,
            WarehouseVerifier.Evaluate(WarehouseScanReport.Failed(WarehouseScanFailure.Cancelled, "cancelled"), Instruction("v1", JobAction.Lock, dto)).Outcome,
            "cancelled scan -> aborted");
        AssertEqual(InstructionOutcome.UiError,
            WarehouseVerifier.Evaluate(WarehouseScanReport.Failed(WarehouseScanFailure.UiError, "not on storage"), Instruction("v1", JobAction.Lock, dto)).Outcome,
            "ui failure -> ui_error");
        AssertEqual(InstructionOutcome.OcrError,
            WarehouseVerifier.Evaluate(WarehouseScanReport.Failed(WarehouseScanFailure.OcrError, "bad ocr"), Instruction("v1", JobAction.Lock, dto)).Outcome,
            "ocr failure -> ocr_error");
    }

    private class FakeActionSource : IWarehouseActionSource
    {
        public WarehouseScanReport Report;
        public readonly List<ObservedDisc> Live = new();
        public readonly List<char> Keys = new();
        public int ScanCalls;
        public readonly List<bool> ScanFilteredFlags = new();
        public bool SelectFails;
        public bool PressFails;
        public bool PressIgnoresKey;

        public FakeActionSource(WarehouseScanReport report)
        {
            Report = report;
            foreach (var entry in report.Discs)
            {
                Live.Add(entry.Observation is { } observation
                    ? observation
                    : new ObservedDisc("Unknown", "1", "S", 0, "atk", Array.Empty<ObservedSubstat>()));
            }
        }

        public int SelectCalls;

        /// <summary>Returns a non-matching disc for the next N re-selects (simulates a stale panel).</summary>
        public int SelectMismatchFirst;

        /// <summary>Ignores the on-the-go callback to exercise the post-scan re-select path.</summary>
        public bool DisableOnTheGo;

        public virtual Task<WarehouseScanReport> ScanAsync(
            CancellationToken cancellationToken,
            Func<ScannedDisc, bool>? shouldStop = null,
            bool filtered = false,
            Func<ScannedDisc, CancellationToken, Task<bool>>? onScanned = null)
        {
            ScanCalls++;
            ScanFilteredFlags.Add(filtered);
            return ScanCoreAsync(cancellationToken, shouldStop, onScanned);
        }

        private async Task<WarehouseScanReport> ScanCoreAsync(
            CancellationToken cancellationToken,
            Func<ScannedDisc, bool>? shouldStop,
            Func<ScannedDisc, CancellationToken, Task<bool>>? onScanned)
        {
            if (DisableOnTheGo)
            {
                return Report;
            }

            var discs = new List<ScannedDisc>();
            foreach (var disc in Report.Discs)
            {
                discs.Add(disc);
                if (onScanned is not null)
                {
                    await onScanned(disc, cancellationToken).ConfigureAwait(false);
                }

                if (shouldStop is not null && shouldStop(disc))
                {
                    break;
                }
            }

            return Report with { Discs = discs };
        }

        public Task<ScannedDisc?> SelectTileAsync(int index, CancellationToken cancellationToken)
        {
            SelectCalls++;
            if (SelectMismatchFirst > 0)
            {
                SelectMismatchFirst--;
                return Task.FromResult<ScannedDisc?>(ToEntry(index, new ObservedDisc(
                    "OtherSet", "1", "S", 0, "atk", Array.Empty<ObservedSubstat>())));
            }

            if (SelectFails || index < 0 || index >= Live.Count)
            {
                return Task.FromResult<ScannedDisc?>(null);
            }

            return Task.FromResult<ScannedDisc?>(ToEntry(index, Live[index]));
        }

        public Task<ScannedDisc?> PressKeyAsync(char key, int index, CancellationToken cancellationToken) =>
            PressCore(key, index);

        public Task<ScannedDisc?> PressSelectedKeyAsync(char key, int index, CancellationToken cancellationToken) =>
            PressCore(key, index);

        private Task<ScannedDisc?> PressCore(char key, int index)
        {
            Keys.Add(key);
            if (PressFails || index < 0 || index >= Live.Count)
            {
                return Task.FromResult<ScannedDisc?>(null);
            }

            if (PressIgnoresKey)
            {
                return Task.FromResult<ScannedDisc?>(ToEntry(index, Live[index]));
            }

            var current = Live[index];
            ObservedDisc updated;
            if (key == 'T')
            {
                updated = current.Locked
                    ? current with { Locked = false, Discarded = false }
                    : current with { Locked = true, Discarded = false };
            }
            else
            {
                updated = current.Locked ? current : current with { Discarded = !current.Discarded };
            }

            Live[index] = updated;
            return Task.FromResult<ScannedDisc?>(ToEntry(index, updated));
        }

        private static ScannedDisc ToEntry(int index, ObservedDisc observed) => new(
            index,
            0,
            index,
            observed,
            observed.Rarity,
            observed.Locked,
            observed.Discarded,
            Array.Empty<string>(),
            observed.SetKey,
            "raw");
    }

    private static async Task TestActionExecutor()
    {
        var dto = MakeDisc("a1");

        async Task<InstructionExecutionResult> Run(JobAction action, WarehouseScanReport report, FakeActionSource source, bool dryRun = false)
        {
            using var executor = new WarehouseActionExecutor(source);
            return await executor.ExecuteAsync(
                new JobInstruction("a1", action, dto, string.Empty),
                new InstructionExecutionContext("job-a", 0, 1, dryRun),
                CancellationToken.None).ConfigureAwait(false);
        }

        var unlockedReport = new WarehouseScanReport(
            WarehouseScanFailure.None, null, 1, 3000, new[] { ScannedEntry(dto, 0, locked: false) });

        var lockSource = new FakeActionSource(unlockedReport);
        var lockResult = await Run(JobAction.Lock, unlockedReport, lockSource);
        AssertEqual(InstructionOutcome.Success, lockResult.Outcome, "lock unlocked succeeds");
        AssertEqual(1, lockSource.Keys.Count, "lock pressed once");
        AssertEqual('T', lockSource.Keys[0], "lock uses T");
        AssertTrue(lockResult.Message?.Contains("pressed T", StringComparison.OrdinalIgnoreCase) == true, "lock message notes the key");
        AssertTrue(lockSource.Live[0].Locked, "lock state applied by the fake");

        var lockedReport = new WarehouseScanReport(
            WarehouseScanFailure.None, null, 1, 3000, new[] { ScannedEntry(dto, 0, locked: true) });
        var alreadyLock = new FakeActionSource(lockedReport);
        AssertEqual(InstructionOutcome.AlreadyCorrect,
            (await Run(JobAction.Lock, lockedReport, alreadyLock)).Outcome, "already locked");
        AssertEqual(0, alreadyLock.Keys.Count, "already locked presses nothing");

        var unlockSource = new FakeActionSource(lockedReport);
        var unlockResult = await Run(JobAction.Unlock, lockedReport, unlockSource);
        AssertEqual(InstructionOutcome.Success, unlockResult.Outcome, "unlock locked succeeds");
        AssertEqual(1, unlockSource.Keys.Count, "unlock pressed once");
        AssertEqual('T', unlockSource.Keys[0], "unlock uses T");
        AssertTrue(!unlockSource.Live[0].Locked, "unlock state applied by the fake");

        var dismantleSource = new FakeActionSource(unlockedReport);
        var dismantleResult = await Run(JobAction.Dismantle, unlockedReport, dismantleSource);
        AssertEqual(InstructionOutcome.Success, dismantleResult.Outcome, "dismantle unlocked succeeds");
        AssertEqual(1, dismantleSource.Keys.Count, "dismantle pressed once");
        AssertEqual('R', dismantleSource.Keys[0], "dismantle uses R");
        AssertTrue(dismantleSource.Live[0].Discarded, "dismantle state applied by the fake");

        var discardedReport = new WarehouseScanReport(
            WarehouseScanFailure.None, null, 1, 3000, new[] { ScannedEntry(dto, 0, discarded: true) });
        var alreadyDismantle = new FakeActionSource(discardedReport);
        AssertEqual(InstructionOutcome.AlreadyCorrect,
            (await Run(JobAction.Dismantle, discardedReport, alreadyDismantle)).Outcome, "already discarded");
        AssertEqual(0, alreadyDismantle.Keys.Count, "already discarded presses nothing");

        // A locked disc is unlocked with T and then marked with R (never R on a locked disc).
        var lockedDismantle = new FakeActionSource(lockedReport);
        var unlockedThenDiscarded = await Run(JobAction.Dismantle, lockedReport, lockedDismantle);
        AssertEqual(InstructionOutcome.Success, unlockedThenDiscarded.Outcome, "locked disc is unlocked then dismantled");
        AssertEqual("T,R", string.Join(",", lockedDismantle.Keys), "locked dismantle presses T then R");
        AssertTrue(!lockedDismantle.Live[0].Locked && lockedDismantle.Live[0].Discarded, "locked disc unlocked and discarded");
        AssertContains(unlockedThenDiscarded.Message ?? "", "pressed T then R", "locked dismantle message notes both keys");

        var lockedDryRun = await Run(JobAction.Dismantle, lockedReport, new FakeActionSource(lockedReport), dryRun: true);
        AssertContains(lockedDryRun.Message ?? "", "would press T then R", "locked dismantle dry-run key hint");

        var unmarkSource = new FakeActionSource(discardedReport);
        var unmarkResult = await Run(JobAction.Unmark, discardedReport, unmarkSource);
        AssertEqual(InstructionOutcome.Success, unmarkResult.Outcome, "unmark discarded succeeds");
        AssertEqual(1, unmarkSource.Keys.Count, "unmark pressed once");
        AssertEqual('R', unmarkSource.Keys[0], "unmark uses R");
        AssertTrue(!unmarkSource.Live[0].Discarded, "unmark state applied by the fake");

        var alreadyUnmark = new FakeActionSource(unlockedReport);
        AssertEqual(InstructionOutcome.AlreadyCorrect,
            (await Run(JobAction.Unmark, unlockedReport, alreadyUnmark)).Outcome, "unmark not discarded is already correct");
        AssertEqual(0, alreadyUnmark.Keys.Count, "unmark not discarded presses nothing");

        var dryRun = await Run(JobAction.Lock, unlockedReport, new FakeActionSource(unlockedReport), dryRun: true);
        AssertEqual(InstructionOutcome.UiError, dryRun.Outcome, "dry run does not execute");
        AssertContains(dryRun.Message ?? "", "Dry run", "dry run prefix");
        AssertContains(dryRun.Message ?? "", "would press T", "dry run key hint");

        var ignoring = new FakeActionSource(unlockedReport) { PressIgnoresKey = true, DisableOnTheGo = true };
        var retry = await Run(JobAction.Lock, unlockedReport, ignoring);
        AssertEqual(InstructionOutcome.UiError, retry.Outcome, "unverified press fails after retries");
        AssertEqual(2, ignoring.Keys.Count, "retry presses once more");

        var selectFails = new FakeActionSource(unlockedReport) { SelectFails = true, DisableOnTheGo = true };
        var reRead = await Run(JobAction.Lock, unlockedReport, selectFails);
        AssertEqual(InstructionOutcome.OcrError, reRead.Outcome, "failed re-read is ocr_error");
        AssertEqual(2, selectFails.SelectCalls, "failed re-read is retried once");
        AssertEqual(0, selectFails.Keys.Count, "failed re-read presses nothing");

        // A stale panel that does not match the instruction is re-selected once and then succeeds.
        var mismatch = new FakeActionSource(unlockedReport) { SelectMismatchFirst = 1, DisableOnTheGo = true };
        var mismatchResult = await Run(JobAction.Lock, unlockedReport, mismatch);
        AssertEqual(InstructionOutcome.Success, mismatchResult.Outcome, "panel mismatch is retried after re-select");
        AssertEqual(2, mismatch.SelectCalls, "panel mismatch triggers a second re-select");
        AssertEqual(1, mismatch.Keys.Count, "panel mismatch presses only after the matching re-read");

        var pressFails = new FakeActionSource(unlockedReport) { PressFails = true, DisableOnTheGo = true };
        var pressNull = await Run(JobAction.Lock, unlockedReport, pressFails);
        AssertEqual(InstructionOutcome.UiError, pressNull.Outcome, "null post-press fails after retries");
        AssertEqual(2, pressFails.Keys.Count, "null post-press retry presses once more");

        // On-the-go: the matching disc is acted on while the scan reads it, the scan stops as
        // soon as every target is resolved, and no tile is re-selected afterwards.
        var discA = MakeDisc("og-a");
        var discB = MakeDisc("og-b", mainStatKey: "atk_");
        var onTheGoReport = new WarehouseScanReport(
            WarehouseScanFailure.None,
            null,
            3,
            3000,
            new[]
            {
                ScannedEntry(discA, 0, locked: false),
                ScannedEntry(MakeDisc("og-other", mainStatKey: "hp_"), 1, locked: false),
                ScannedEntry(discB, 2, locked: false),
                ScannedEntry(MakeDisc("og-late", mainStatKey: "def_"), 3, locked: false),
            });
        var onTheGoInstructions = new[]
        {
            new JobInstruction("og-a", JobAction.Lock, discA, string.Empty),
            new JobInstruction("og-b", JobAction.Lock, discB, string.Empty),
        };
        var onTheGoSource = new FakeActionSource(onTheGoReport);
        using (var executor = new WarehouseActionExecutor(onTheGoSource))
        {
            var firstOnTheGo = await executor.ExecuteAsync(
                onTheGoInstructions[0],
                new InstructionExecutionContext("job-otg", 0, 2, false, onTheGoInstructions),
                CancellationToken.None);
            AssertEqual(InstructionOutcome.Success, firstOnTheGo.Outcome, "on-the-go first target locked");
            AssertEqual(2, onTheGoSource.Keys.Count, "on-the-go actions ran during the batch scan for both targets");
            AssertEqual(0, onTheGoSource.SelectCalls, "on-the-go pressed without re-selecting a tile");
            AssertTrue(onTheGoSource.Live[0].Locked && onTheGoSource.Live[2].Locked, "both targets locked during the scan");

            var secondOnTheGo = await executor.ExecuteAsync(
                onTheGoInstructions[1],
                new InstructionExecutionContext("job-otg", 1, 2, false, onTheGoInstructions),
                CancellationToken.None);
            AssertEqual(InstructionOutcome.Success, secondOnTheGo.Outcome, "on-the-go second target resolved from the scan");
            AssertEqual(1, onTheGoSource.ScanCalls, "one scan for the batch");
            AssertEqual(2, onTheGoSource.Keys.Count, "exactly one key per target");
            AssertEqual(0, onTheGoSource.SelectCalls, "second instruction did not re-select a tile");
            AssertTrue(onTheGoSource.Live[0].Locked && onTheGoSource.Live[2].Locked, "both targets locked in game");
        }

        // Merged triage job: lock and discard instructions act in the same scan. A locked
        // discard target gets T then R on its selected tile.
        var mergeLock = MakeDisc("mg-lock");
        var mergeDiscard = MakeDisc("mg-discard", mainStatKey: "atk_");
        var mergeReport = new WarehouseScanReport(
            WarehouseScanFailure.None,
            null,
            2,
            3000,
            new[]
            {
                ScannedEntry(mergeLock, 0, locked: false),
                ScannedEntry(mergeDiscard, 1, locked: true),
            });
        var mergeInstructions = new[]
        {
            new JobInstruction("mg-lock", JobAction.Lock, mergeLock, string.Empty),
            new JobInstruction("mg-discard", JobAction.Dismantle, mergeDiscard, string.Empty),
        };
        var mergeSource = new FakeActionSource(mergeReport);
        using (var executor = new WarehouseActionExecutor(mergeSource))
        {
            var mergeLockResult = await executor.ExecuteAsync(
                mergeInstructions[0],
                new InstructionExecutionContext("job-merge", 0, 2, false, mergeInstructions),
                CancellationToken.None);
            AssertEqual(InstructionOutcome.Success, mergeLockResult.Outcome, "merged lock succeeds during the scan");
            var mergeDiscardResult = await executor.ExecuteAsync(
                mergeInstructions[1],
                new InstructionExecutionContext("job-merge", 1, 2, false, mergeInstructions),
                CancellationToken.None);
            AssertEqual(InstructionOutcome.Success, mergeDiscardResult.Outcome, "merged discard succeeds during the same scan");
            AssertEqual(1, mergeSource.ScanCalls, "merged lock and discard share one scan");
            AssertEqual(0, mergeSource.SelectCalls, "merged actions press without re-selecting tiles");
            AssertEqual("T,T,R", string.Join(",", mergeSource.Keys), "merged presses lock T then unlock T and discard R");
            AssertTrue(mergeSource.Live[0].Locked, "merged lock target locked");
            AssertTrue(!mergeSource.Live[1].Locked && mergeSource.Live[1].Discarded, "merged discard target unlocked and discarded");
        }

        // Duplicate discs: two instructions with the same fingerprint must act on two separate
        // tiles. The second duplicate is not reported as already correct on the first tile.
        var dup = MakeDisc("dup");
        var dupReport = new WarehouseScanReport(
            WarehouseScanFailure.None,
            null,
            2,
            3000,
            new[]
            {
                ScannedEntry(dup, 0, locked: false),
                ScannedEntry(dup, 1, locked: false),
            });
        var dupInstructions = new[]
        {
            new JobInstruction("dup-1", JobAction.Lock, dup, string.Empty),
            new JobInstruction("dup-2", JobAction.Lock, dup, string.Empty),
        };
        var dupSource = new FakeActionSource(dupReport);
        using (var executor = new WarehouseActionExecutor(dupSource))
        {
            var dupFirst = await executor.ExecuteAsync(
                dupInstructions[0],
                new InstructionExecutionContext("job-dup", 0, 2, false, dupInstructions),
                CancellationToken.None);
            var dupSecond = await executor.ExecuteAsync(
                dupInstructions[1],
                new InstructionExecutionContext("job-dup", 1, 2, false, dupInstructions),
                CancellationToken.None);
            AssertEqual(InstructionOutcome.Success, dupFirst.Outcome, "duplicate lock first succeeds");
            AssertEqual(InstructionOutcome.Success, dupSecond.Outcome, "duplicate lock second locks the other tile");
            AssertEqual("T,T", string.Join(",", dupSource.Keys), "duplicate lock presses T twice");
            AssertEqual(1, dupSource.ScanCalls, "duplicate lock uses one scan");
            AssertEqual(0, dupSource.SelectCalls, "duplicate lock does not re-select tiles");
            AssertTrue(dupSource.Live[0].Locked && dupSource.Live[1].Locked, "both duplicate tiles locked");
        }

        // Same duplicate case through the post-scan re-select path: each tile is claimed once.
        var dupPostSource = new FakeActionSource(dupReport) { DisableOnTheGo = true };
        using (var executor = new WarehouseActionExecutor(dupPostSource))
        {
            var postFirst = await executor.ExecuteAsync(
                dupInstructions[0],
                new InstructionExecutionContext("job-dup-post", 0, 2, false, dupInstructions),
                CancellationToken.None);
            var postSecond = await executor.ExecuteAsync(
                dupInstructions[1],
                new InstructionExecutionContext("job-dup-post", 1, 2, false, dupInstructions),
                CancellationToken.None);
            AssertEqual(InstructionOutcome.Success, postFirst.Outcome, "post-scan duplicate first succeeds");
            AssertEqual(InstructionOutcome.Success, postSecond.Outcome, "post-scan duplicate second locks the other tile");
            AssertEqual("T,T", string.Join(",", dupPostSource.Keys), "post-scan duplicate presses T twice");
            AssertEqual(1, dupPostSource.ScanCalls, "post-scan duplicate uses one scan");
            AssertTrue(dupPostSource.Live[0].Locked && dupPostSource.Live[1].Locked, "post-scan both duplicate tiles locked");
        }

        // On-the-go press that cannot be verified: the post-scan path re-selects and retries.
        var retryOnTheGoSource = new FakeActionSource(unlockedReport) { PressIgnoresKey = true };
        var retryOnTheGo = await Run(JobAction.Lock, unlockedReport, retryOnTheGoSource);
        AssertEqual(InstructionOutcome.UiError, retryOnTheGo.Outcome, "unverified on-the-go press falls back and fails after retries");
        AssertTrue(retryOnTheGoSource.Keys.Count == 3, $"one on-the-go press plus two re-select presses ({retryOnTheGoSource.Keys.Count})");
        AssertEqual(2, retryOnTheGoSource.SelectCalls, "fallback path re-selected twice");

        var other = MakeDisc("other", mainStatKey: "atk_");
        var notFoundReport = new WarehouseScanReport(
            WarehouseScanFailure.None, null, 1, 3000, new[] { ScannedEntry(other, 0) });
        var notFound = new FakeActionSource(notFoundReport);
        AssertEqual(InstructionOutcome.NotFound,
            (await Run(JobAction.Lock, notFoundReport, notFound)).Outcome, "no match -> not_found");
        AssertEqual(0, notFound.Keys.Count, "not_found presses nothing");

        var ocrReport = new WarehouseScanReport(
            WarehouseScanFailure.None,
            null,
            2,
            3000,
            new[] { ScannedEntry(other, 0), UnreadableEntry(1) });
        var ocrError = new FakeActionSource(ocrReport);
        AssertEqual(InstructionOutcome.OcrError,
            (await Run(JobAction.Lock, ocrReport, ocrError)).Outcome, "unreadable tile -> ocr_error");
        AssertEqual(0, ocrError.Keys.Count, "ocr_error presses nothing");

        AssertEqual(InstructionOutcome.Aborted,
            (await Run(JobAction.Lock, WarehouseScanReport.Failed(WarehouseScanFailure.Cancelled, "cancelled"), new FakeActionSource(WarehouseScanReport.Failed(WarehouseScanFailure.Cancelled, "cancelled")))).Outcome,
            "cancelled scan -> aborted");
        AssertEqual(InstructionOutcome.UiError,
            (await Run(JobAction.Lock, WarehouseScanReport.Failed(WarehouseScanFailure.UiError, "ui"), new FakeActionSource(WarehouseScanReport.Failed(WarehouseScanFailure.UiError, "ui")))).Outcome,
            "ui failure -> ui_error");
        AssertEqual(InstructionOutcome.OcrError,
            (await Run(JobAction.Lock, WarehouseScanReport.Failed(WarehouseScanFailure.OcrError, "ocr"), new FakeActionSource(WarehouseScanReport.Failed(WarehouseScanFailure.OcrError, "ocr")))).Outcome,
            "ocr failure -> ocr_error");

        var equipSource = new FakeActionSource(unlockedReport);
        var equip = await Run(JobAction.Equip, unlockedReport, equipSource);
        AssertEqual(InstructionOutcome.UiError, equip.Outcome, "equip unavailable in M3");
        AssertEqual(0, equipSource.ScanCalls, "equip did not scan");
    }

    private static async Task TestActionExecutorScanCache()
    {
        var dto = MakeDisc("a1");
        var report = new WarehouseScanReport(
            WarehouseScanFailure.None, null, 1, 3000, new[] { ScannedEntry(dto, 0, locked: false) });
        var source = new FakeActionSource(report);
        using var executor = new WarehouseActionExecutor(source);

        var first = await executor.ExecuteAsync(
            new JobInstruction("a1", JobAction.Lock, dto, string.Empty),
            new InstructionExecutionContext("job-cache", 0, 2, false),
            CancellationToken.None).ConfigureAwait(false);
        var second = await executor.ExecuteAsync(
            new JobInstruction("a1b", JobAction.Lock, dto, string.Empty),
            new InstructionExecutionContext("job-cache", 1, 2, false),
            CancellationToken.None).ConfigureAwait(false);

        AssertEqual(InstructionOutcome.Success, first.Outcome, "first lock succeeds");
        AssertEqual(InstructionOutcome.NotFound, second.Outcome, "second instruction does not reuse the claimed tile");
        AssertEqual(1, source.ScanCalls, "one scan per job");
        AssertEqual(1, source.Keys.Count, "only one key press for the state change");
    }

    private sealed class FakeScanSource : IWarehouseScanSource
    {
        public int Calls;
        public required WarehouseScanReport Report;

        public Task<WarehouseScanReport> ScanAsync(CancellationToken cancellationToken, Func<ScannedDisc, bool>? shouldStop = null)
        {
            Calls++;
            return Task.FromResult(Report);
        }
    }

    private static async Task TestVerifyExecutor(GameCatalogs catalogs)
    {
        var dto = MakeDisc("x1", locked: false);
        var source = new FakeScanSource
        {
            Report = new WarehouseScanReport(
                WarehouseScanFailure.None,
                null,
                1,
                3000,
                new[] { ScannedEntry(dto, 0, locked: false) }),
        };
        using var executor = new WarehouseVerifyExecutor(catalogs, source);

        // Equip is not available in M2 and must not trigger a scan.
        var equip = await executor.ExecuteAsync(
            new JobInstruction("e1", JobAction.Equip, dto, "Ellen"),
            new InstructionExecutionContext("job-a", 0, 1, false),
            CancellationToken.None);
        AssertEqual(InstructionOutcome.UiError, equip.Outcome, "equip unavailable in M2");
        AssertEqual(0, source.Calls, "equip did not scan");

        // Two lock instructions in the same job share one scan.
        var first = await executor.ExecuteAsync(
            new JobInstruction("x1", JobAction.Lock, dto, string.Empty),
            new InstructionExecutionContext("job-a", 0, 2, false),
            CancellationToken.None);
        var second = await executor.ExecuteAsync(
            new JobInstruction("x1b", JobAction.Lock, dto, string.Empty),
            new InstructionExecutionContext("job-a", 1, 2, false),
            CancellationToken.None);
        AssertEqual(InstructionOutcome.UiError, first.Outcome, "lock verify-only result");
        AssertEqual(InstructionOutcome.UiError, second.Outcome, "second instruction result");
        AssertEqual(1, source.Calls, "one scan per job");

        // A new job scans again.
        _ = await executor.ExecuteAsync(
            new JobInstruction("x1c", JobAction.Lock, dto, string.Empty),
            new InstructionExecutionContext("job-b", 0, 1, false),
            CancellationToken.None);
        AssertEqual(2, source.Calls, "new job triggers a new scan");
    }

    private static void TestFilterPlanner(GameCatalogs catalogs)
    {
        var setKeys = catalogs.DiscSetNames.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
        AssertTrue(setKeys.Count >= 32, $"catalog has at least 32 sets, got {setKeys.Count}");

        JobInstruction Instr(string id, string set, string slot)
        {
            var disc = MakeDisc(id, slotKey: slot, substats: new[] { Sub("atk_", 1) });
            disc.SetKey = set;
            return new JobInstruction(id, JobAction.Lock, disc, string.Empty);
        }

        // Five distinct sets with a cap of 4 split into two contiguous batches.
        var instructions = new[]
        {
            Instr("b1", "AlphaSet", "2"),
            Instr("b2", "BetaSet", "1"),
            Instr("b3", "GammaSet", "2"),
            Instr("b4", "DeltaSet", "3"),
            Instr("b5", "EpsilonSet", "1"),
        };
        var batches = DriveDiscFilterPlanner.BuildWarehouseBatches(instructions, 4, 32);
        AssertEqual(2, batches.Count, "batch count with 5 sets and cap 4");
        AssertEqual(0, batches[0].StartIndex, "batch 1 start");
        AssertEqual(3, batches[0].EndIndex, "batch 1 end");
        AssertEqual(4, batches[0].Sets.Length, "batch 1 set count");
        AssertEqual("AlphaSet,BetaSet,DeltaSet,GammaSet", string.Join(",", batches[0].Sets), "batch 1 sets sorted union");
        AssertEqual("1,2,3", string.Join(",", batches[0].Partitions), "batch 1 partitions sorted union");
        AssertTrue(batches[0].HasFilter, "batch 1 has filter");
        AssertEqual(4, batches[1].StartIndex, "batch 2 start");
        AssertEqual(4, batches[1].EndIndex, "batch 2 end");
        AssertEqual("EpsilonSet", string.Join(",", batches[1].Sets), "batch 2 set");
        AssertEqual("1", string.Join(",", batches[1].Partitions), "batch 2 partition");

        // Selecting every set and every partition does not narrow the list: skip the filter.
        var allSets = new List<JobInstruction>();
        for (var i = 0; i < setKeys.Count; i++)
        {
            allSets.Add(Instr($"s{i}", setKeys[i], ((i % 6) + 1).ToString()));
        }

        var allBatch = DriveDiscFilterPlanner.BuildWarehouseBatches(allSets, setKeys.Count, setKeys.Count);
        AssertEqual(1, allBatch.Count, "single batch when cap covers all sets");
        AssertTrue(allBatch[0].SkipFilter, "full catalog + all partitions skips filter");
        AssertTrue(!allBatch[0].HasFilter, "skipped batch has no filter");
        AssertEqual(0, allBatch[0].Partitions.Length, "all six partitions are dropped from the batch");

        // Six partitions with a few sets: the set filter stays, but no slot button is selected.
        var sixSlots = Enumerable.Range(1, 6)
            .Select(n => Instr($"p{n}", "AlphaSet", n.ToString()))
            .ToArray();
        var sixBatch = DriveDiscFilterPlanner.BuildWarehouseBatches(sixSlots, 4, 32);
        AssertEqual(0, sixBatch[0].Partitions.Length, "all six slots select no partition");
        AssertTrue(sixBatch[0].HasFilter, "set filter still narrows the list with all slots");

        // Agent equipment applies only the set portion.
        var agentRequest = DriveDiscFilterPlanner.ForAgentSet("WoodpeckerElectro");
        AssertEqual("WoodpeckerElectro", string.Join(",", agentRequest.Sets), "agent set");
        AssertEqual(0, agentRequest.Partitions.Length, "agent has no partitions");

        // NormalizeSets trims, de-duplicates and caps while preserving order.
        var normalized = DriveDiscFilterPlanner.NormalizeSets(new[] { " A ", "b", "a", "", "c", "d", "e" }, 4);
        AssertEqual("A,b,c,d", string.Join(",", normalized), "normalize sets");

        // Warehouse order: partitions before sets, dialog reset before selecting sets, close last.
        var warehouseSteps = DriveDiscFilterPlan.StepsFor(FilterContext.Warehouse, hasPartitions: true, hasSets: true, drawerAlreadyOpen: false);
        AssertEqual(
            "OpenDrawer,ResetDrawer,SelectPartitions,OpenSetDialog,ResetSetDialog,SelectSets,ConfirmSetDialog,CloseDrawer,VerifyActive",
            string.Join(",", warehouseSteps),
            "warehouse filter step order");
        var agentSteps = DriveDiscFilterPlan.StepsFor(FilterContext.Agent, hasPartitions: true, hasSets: true, drawerAlreadyOpen: false);
        AssertTrue(!agentSteps.Contains(FilterOperationStep.SelectPartitions), "agent never selects partitions");
        AssertTrue(agentSteps.ToList().IndexOf(FilterOperationStep.ResetDrawer) < agentSteps.ToList().IndexOf(FilterOperationStep.OpenSetDialog),
            "agent resets drawer before sets");

        // Set-name matching: display name and drawer selected row.
        AssertEqual("WoodpeckerElectro", DriveDiscFilterMatcher.CanonicalSetKey(catalogs, "woodpeckerelectro"), "canonical key case-insensitive");
        AssertEqual<string?>(null, DriveDiscFilterMatcher.CanonicalSetKey(catalogs, "NopeSet"), "unknown key");
        AssertEqual("WoodpeckerElectro", DriveDiscFilterMatcher.MatchSetName(catalogs, "Woodpecker Electro"), "display name match");
        AssertEqual("MonumentOfTheStar", DriveDiscFilterMatcher.MatchSetName(catalogs, "Monument of the Star - DEF×17"), "drawer row match");
        AssertEqual<string?>(null, DriveDiscFilterMatcher.MatchSetName(catalogs, "No Such Set"), "unknown name");
        AssertEqual("KingOfTheSummit", DriveDiscFilterMatcher.MatchSetName(catalogs, "Summit"), "partial single line name");
        AssertEqual("PhaethonsMelody", DriveDiscFilterMatcher.MatchSetName(catalogs, "Melody"), "partial apostrophe name");
        AssertEqual("BranchBladeSong", DriveDiscFilterMatcher.MatchSetName(catalogs, "Blade Song"), "partial ampersand name");
        AssertEqual<string?>(null, DriveDiscFilterMatcher.MatchSetName(catalogs, "Electro"), "ambiguous partial name fails closed");
    }

    private static void TestFilteredWalk()
    {
        static IReadOnlyList<IReadOnlyList<bool>> Grid(params bool[][] rows) => rows;

        var empty = Grid(
            new[] { false, false, false, false },
            new[] { false, false, false, false },
            new[] { false, false, false, false });
        AssertTrue(FilteredWalkPlan.IsEmptyView(empty), "all-empty grid is an empty filtered view");
        AssertEqual(0, FilteredWalkPlan.CountOccupied(empty), "empty occupied count");
        var emptyPlan = FilteredWalkPlan.CellsToScan(empty, 4, 0, 0, true, true, 0);
        AssertEqual(0, emptyPlan.Cells.Count, "empty list yields no cells");
        AssertEqual(0, emptyPlan.NextFilteredIndex, "empty list keeps index 0");

        // Short filtered result that fits on one visible page (no scrollbar thumb needed).
        var onePage = Grid(
            new[] { true, true, true, true },
            new[] { true, true, false, false },
            new[] { false, false, false, false },
            new[] { false, false, false, false });
        AssertTrue(FilteredWalkPlan.IsOnePage(onePage, 4), "short list fits one page");
        AssertEqual(6, FilteredWalkPlan.CountOccupied(onePage), "one-page occupied count");
        var onePagePlan = FilteredWalkPlan.CellsToScan(onePage, 4, 0, 0, true, true, 0);
        AssertEqual(6, onePagePlan.Cells.Count, "one-page cells");
        AssertEqual(6, onePagePlan.NextFilteredIndex, "next filtered index");
        AssertEqual(0, onePagePlan.Cells[0].FilteredIndex, "first cell index 0");
        AssertEqual(4, onePagePlan.Cells[4].FilteredIndex, "row 1 col 0 index 4");
        AssertEqual(5, onePagePlan.Cells[5].FilteredIndex, "row 1 col 1 index 5");
        AssertTrue(onePagePlan.Cells.All(cell => cell.FilteredIndex == cell.Row * 4 + cell.Column), "filtered index is row-major over occupied tiles");

        // Partial last row across pages: filtered indices are positions in the filtered list.
        var partial = Grid(
            new[] { true, true, true, true },
            new[] { true, true, false, false },
            new[] { true, false, false, false },
            new[] { false, false, false, false },
            new[] { false, false, false, false },
            new[] { false, false, false, false });
        var page1 = FilteredWalkPlan.CellsToScan(partial, 4, 0, 0, true, false, 0);
        AssertEqual(7, page1.Cells.Count, "partial row page cells");
        AssertEqual(7, page1.NextFilteredIndex, "partial row next index");
        AssertEqual(6, page1.Cells[6].FilteredIndex, "partial row last index");
        AssertTrue(page1.Cells.All(cell => cell.Row <= 2), "non-bottom page skips edge row");
        // Bottom view shows global rows 2..5; row 2 was already scanned and rows 3..5 are empty.
        var bottomView = Grid(
            new[] { true, false, false, false },
            new[] { false, false, false, false },
            new[] { false, false, false, false },
            new[] { false, false, false, false });
        var page2 = FilteredWalkPlan.CellsToScan(bottomView, 4, 2, 3, false, true, page1.NextFilteredIndex);
        AssertEqual(0, page2.Cells.Count, "trailing empty page has no cells");
        AssertTrue(FilteredWalkPlan.CoversFilteredList(page1.Cells.Select(cell => cell.FilteredIndex).ToList()), "filtered list covered exactly once from 0");
        AssertTrue(!FilteredWalkPlan.CoversFilteredList(new[] { 0, 2 }), "gap fails coverage");
        AssertTrue(!FilteredWalkPlan.CoversFilteredList(new[] { 1, 0 }), "out-of-order fails coverage");
        AssertTrue(FilteredWalkPlan.HasOccupiedBetween(partial, 0, 2), "occupied rows 0..2 detected");
        AssertTrue(!FilteredWalkPlan.HasOccupiedBetween(partial, 3, 5), "trailing rows empty");
    }

    private static void TestFilterSettings()
    {
        var defaults = new ManagerSettings();
        AssertTrue(defaults.UseInGameFilters, "UseInGameFilters defaults to true");
        var loaded = JsonSerializer.Deserialize<ManagerSettings>(
            JsonSerializer.Serialize(new ManagerSettings { UseInGameFilters = false }, JsonDefaults.Settings),
            JsonDefaults.Settings)!;
        AssertTrue(!loaded.UseInGameFilters, "UseInGameFilters round-trips through settings JSON");
        var missing = JsonSerializer.Deserialize<ManagerSettings>("{}", JsonDefaults.Settings)!;
        AssertTrue(missing.UseInGameFilters, "missing JSON field keeps the default on");
    }

    private static void TestFilterOccupancy(GameCatalogs catalogs)
    {
        var profile = ScanProfileFile.Load().ResolveRequired("warehouse-en-1920x1080");
        using var blank = new Bitmap(192, 108);
        using (var graphics = Graphics.FromImage(blank))
        {
            graphics.Clear(Color.Black);
        }

        AssertTrue(!FilterProbe.IsCellOccupied(blank, profile, 0, 0), "dark empty cell is not occupied");
        AssertTrue(!FilterProbe.IsCellOccupied(blank, profile, 1, 2), "dark empty cell row 1 col 2 not occupied");

        var center = FilterProbe.CellCenter(profile, 0, 0);
        var sx = 192 / 1920.0;
        var sy = 108 / 1080.0;
        using var occupied = new Bitmap(192, 108);
        using (var graphics = Graphics.FromImage(occupied))
        {
            graphics.Clear(Color.Black);
            var rect = FilterProbe.RectAround(center, FilterProbe.OccupancyHalfSize, FilterProbe.OccupancyHalfSize);
            graphics.FillRectangle(Brushes.LightGray,
                (int)Math.Floor(rect[0] * sx),
                (int)Math.Floor(rect[1] * sy),
                Math.Max(1, (int)Math.Ceiling((rect[2] - rect[0]) * sx)),
                Math.Max(1, (int)Math.Ceiling((rect[3] - rect[1]) * sy)));
        }

        AssertTrue(FilterProbe.IsCellOccupied(occupied, profile, 0, 0), "bright tile cell is occupied");
        AssertTrue(!FilterProbe.IsCellOccupied(occupied, profile, 0, 1), "untouched neighboring cell stays empty");
    }

    private static void TestProbeRegionMapping()
    {
        var profile = ScanProfileFile.Load().ResolveRequired("warehouse-en-1920x1080");
        const int width = 192;
        const int height = 108;
        var redPoint = new[] { 300, 300 };
        var partitionPoint = new[] { 500, 500 };
        var markRect = new[] { 700, 700, 760, 740 };
        var activeRect = new[] { 1000, 200, 1070, 270 };
        using var full = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(full))
        {
            graphics.Clear(Color.Black);
            FillStandard(FilterProbe.RectAround(redPoint, FilterProbe.CloseButtonHalfWidth, FilterProbe.CloseButtonHalfHeight),
                Color.FromArgb(220, 40, 40));
            FillStandard(FilterProbe.RectAround(partitionPoint, FilterProbe.SelectedButtonHalfWidth, FilterProbe.SelectedButtonHalfHeight),
                Color.FromArgb(0, 139, 255));
            FillStandard(markRect, Color.FromArgb(254, 222, 0));
            FillStandard(activeRect, Color.FromArgb(0, 139, 255));

            void FillStandard(int[] rect, Color color)
            {
                var sx = width / 1920.0;
                var sy = height / 1080.0;
                var left = (int)Math.Floor(rect[0] * sx);
                var top = (int)Math.Floor(rect[1] * sy);
                var right = (int)Math.Ceiling(rect[2] * sx);
                var bottom = (int)Math.Ceiling(rect[3] * sy);
                using var brush = new SolidBrush(color);
                graphics.FillRectangle(brush, left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
            }
        }

        var fullSize = new Size(width, height);

        // Cropped probe frame covering only the red button region.
        var redStandard = FilterProbe.RectAround(redPoint, FilterProbe.CloseButtonHalfWidth, FilterProbe.CloseButtonHalfHeight);
        var redPixels = FilterProbe.ScaleRect(profile, fullSize, Rectangle.FromLTRB(redStandard[0], redStandard[1], redStandard[2], redStandard[3]));
        using (var crop = full.Clone(redPixels, full.PixelFormat))
        using (var frame = new ProbeFrame(crop, redPixels, fullSize, profile.StandardScreen))
        {
            AssertTrue(FilterProbe.IsRedButton(full, profile, redPoint), "full frame red button detected");
            AssertTrue(FilterProbe.IsRedButton(frame, profile, redPoint), "region frame red button detected");
            AssertTrue(frame.Width < width || frame.Height < height, $"red probe captured a smaller region ({frame.Width}x{frame.Height})");
            AssertTrue(!FilterProbe.IsRedButton(frame, profile, new[] { 1500, 900 }), "region frame rejects non-red point");
            AssertEqual(Rectangle.Empty, frame.MapRect(markRect), "rect outside captured region does not map");
        }

        // Each probe type must give the same answer from a cropped region as from the full frame.
        var partitionStandard = FilterProbe.RectAround(partitionPoint, FilterProbe.SelectedButtonHalfWidth, FilterProbe.SelectedButtonHalfHeight);
        var partitionPixels = FilterProbe.ScaleRect(profile, fullSize, Rectangle.FromLTRB(partitionStandard[0], partitionStandard[1], partitionStandard[2], partitionStandard[3]));
        using (var crop = full.Clone(partitionPixels, full.PixelFormat))
        using (var frame = new ProbeFrame(crop, partitionPixels, fullSize, profile.StandardScreen))
        {
            AssertTrue(FilterProbe.IsButtonSelected(full, profile, partitionPoint), "full frame selected button detected");
            AssertTrue(FilterProbe.IsButtonSelected(frame, profile, partitionPoint), "region frame selected button detected");
            AssertTrue(!FilterProbe.IsButtonSelected(frame, profile, redPoint), "region frame rejects unselected point");
        }

        var markPixels = FilterProbe.ScaleRect(profile, fullSize, Rectangle.FromLTRB(markRect[0], markRect[1], markRect[2], markRect[3]));
        using (var crop = full.Clone(markPixels, full.PixelFormat))
        using (var frame = new ProbeFrame(crop, markPixels, fullSize, profile.StandardScreen))
        {
            AssertTrue(FilterProbe.IsSetMarkSelected(full, profile, markRect), "full frame set mark detected");
            AssertTrue(FilterProbe.IsSetMarkSelected(frame, profile, markRect), "region frame set mark detected");
            AssertTrue(FilterProbe.BlueFraction(frame, profile, markRect) < FilterProbe.BlueMinimumFraction, "region frame does not report blue on yellow mark");
        }

        var activePixels = FilterProbe.ScaleRect(profile, fullSize, Rectangle.FromLTRB(activeRect[0], activeRect[1], activeRect[2], activeRect[3]));
        using (var crop = full.Clone(activePixels, full.PixelFormat))
        using (var frame = new ProbeFrame(crop, activePixels, fullSize, profile.StandardScreen))
        {
            AssertTrue(FilterProbe.IsFilterButtonActive(full, profile, activeRect), "full frame active filter detected");
            AssertTrue(FilterProbe.IsFilterButtonActive(frame, profile, activeRect), "region frame active filter detected");
            AssertTrue(FilterProbe.BlueFraction(frame, profile, activeRect) > 0.5, "region frame blue fraction matches blue fill");
        }
    }

    private sealed class FakeFilterDevice : IFilterDevice
    {
        public const int FrameWidth = 192;
        public const int FrameHeight = 108;
        private readonly ScanProfile _profile;
        private readonly GameCatalogs _catalogs;
        private readonly List<string> _keys;

        public readonly List<string> Actions = new();
        public readonly List<int> SelectedPartitions = new();
        public readonly List<string> SelectedSets = new();
        public bool DrawerOpen;
        public bool DialogOpen;
        public bool Applied;
        public bool Blank;
        public bool IgnoreControls;
        public bool StuckActive;
        public bool AgentGuidesVisible;
        public int ScrollRow;

        public bool IsAgentGuidesVisible() => AgentGuidesVisible;

        /// <summary>Action keys whose next click(s) are dropped (simulates a click the game missed).</summary>
        public readonly Dictionary<string, int> DropNextClicks = new(StringComparer.Ordinal);

        /// <summary>Clicking one tile also selects another (simulates a tile already marked before its turn).</summary>
        public readonly Dictionary<string, string> ClickAlsoSelects = new(StringComparer.Ordinal);

        /// <summary>Number of injected delay ticks a state change stays invisible for (simulates UI lag).</summary>
        public int VisibleDelayPolls;

        /// <summary>Delay ticks after Confirm before the drawer's selected-set rows render.</summary>
        public int SelectedRowsDelayPolls;
        public int CaptureCalls;
        public int DelayCalls;

        private int _lagPollsRemaining;
        private bool _lagPending;
        private bool _selectedRowsVisible = true;
        private int _selectedRowsPollsRemaining;
        private bool _visDrawerOpen;
        private bool _visDialogOpen;
        private bool _visApplied;
        private bool _visBlank;
        private bool _visStuckActive;
        private int[] _visPartitions = Array.Empty<int>();
        private string[] _visSets = Array.Empty<string>();
        private string[] _visSelectedRows = Array.Empty<string>();
        private int _visScrollRow;

        private void MarkChanged()
        {
            if (VisibleDelayPolls <= 0)
            {
                CopyVisible();
                _lagPending = false;
                _lagPollsRemaining = 0;
                return;
            }

            // A state change becomes visible only after the injected delay advances
            // VisibleDelayPolls times: tests stay fast because the delay is virtual.
            _lagPending = true;
            _lagPollsRemaining = VisibleDelayPolls;
        }

        /// <summary>
        /// Virtual delay hook passed to the controller. It advances the simulated UI state one
        /// poll per call and completes synchronously so the whole suite stays fast and deterministic.
        /// </summary>
        public Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
        {
            _ = milliseconds;
            cancellationToken.ThrowIfCancellationRequested();
            DelayCalls++;
            if (_lagPending && VisibleDelayPolls > 0)
            {
                _lagPollsRemaining--;
                if (_lagPollsRemaining <= 0)
                {
                    CopyVisible();
                    _lagPending = false;
                    _lagPollsRemaining = 0;
                }
            }

            if (!_selectedRowsVisible && SelectedRowsDelayPolls > 0)
            {
                _selectedRowsPollsRemaining--;
                if (_selectedRowsPollsRemaining <= 0)
                {
                    _selectedRowsVisible = true;
                    if (!_lagPending)
                    {
                        CopyVisible();
                    }
                }
            }

            return Task.CompletedTask;
        }

        private void SyncVisible()
        {
            if (VisibleDelayPolls <= 0)
            {
                CopyVisible();
                _lagPending = false;
                _lagPollsRemaining = 0;
            }
        }

        private void CopyVisible()
        {
            _visDrawerOpen = DrawerOpen;
            _visDialogOpen = DialogOpen;
            _visApplied = Applied;
            _visBlank = Blank;
            _visStuckActive = StuckActive;
            _visPartitions = SelectedPartitions.ToArray();
            _visSets = SelectedSets.ToArray();
            _visSelectedRows = _selectedRowsVisible ? SelectedSets.ToArray() : Array.Empty<string>();
            _visScrollRow = ScrollRow;
        }

        public FakeFilterDevice(FilterContext context, ScanProfile warehouse, ScanProfile agent, GameCatalogs catalogs)
        {
            _profile = context == FilterContext.Agent ? agent : warehouse;
            _catalogs = catalogs;
            _keys = catalogs.DiscSetNames.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
        }

        private FilterSetDialogLayout Dialog => _profile.Filter!.SetDialog;
        private DriveDiscFilterDrawerLayout Drawer => _profile.Filter!.Drawer;

        public void SeedActive(string setKey)
        {
            SelectedSets.Add(setKey);
            Applied = true;
            MarkChanged();
        }

        public readonly List<Rectangle> RegionCaptures = new();

        public ProbeFrame CaptureRegion(int[] standardRect)
        {
            var standard = new Rectangle(0, 0, _profile.StandardScreen[0], _profile.StandardScreen[1]);
            var bounds = Rectangle.Intersect(
                Rectangle.FromLTRB(
                    Math.Min(standardRect[0], standardRect[2]),
                    Math.Min(standardRect[1], standardRect[3]),
                    Math.Max(standardRect[0], standardRect[2]),
                    Math.Max(standardRect[1], standardRect[3])),
                standard);
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                bounds = new Rectangle(0, 0, 1, 1);
            }

            var pixel = FilterProbe.ScaleRect(_profile, new Size(FrameWidth, FrameHeight), bounds);
            RegionCaptures.Add(pixel);
            using var full = Capture();
            var crop = full.Clone(pixel, full.PixelFormat);
            return new ProbeFrame(crop, pixel, new Size(FrameWidth, FrameHeight), _profile.StandardScreen);
        }

        public Bitmap Capture()
        {
            CaptureCalls++;
            SyncVisible();
            var frame = new Bitmap(FrameWidth, FrameHeight);
            using var graphics = Graphics.FromImage(frame);
            graphics.Clear(Color.Black);
            if (_visBlank)
            {
                return frame;
            }

            // A real game frame always has lit UI content; blank captures are modelled by the
            // early black return above so the frame-sanity check distinguishes the two.
            graphics.Clear(Color.FromArgb(30, 32, 38));
            var blue = Color.FromArgb(0, 139, 255);
            var red = Color.FromArgb(220, 40, 40);
            var yellow = Color.FromArgb(254, 222, 0);

            if (_visDialogOpen)
            {
                // Tile bodies make scroll motion visible in the dialog grid pixels; the shade
                // depends on the tile position so a scrolled page shows different pixels.
                foreach (var (row, column, key) in VisibleTiles(_visScrollRow))
                {
                    var topLeft = CellTopLeft(row, column);
                    var shade = 30 + (_keys.IndexOf(key) * 6);
                    FillStandard(graphics,
                        topLeft[0] + 8, topLeft[1] + 8,
                        topLeft[0] + Dialog.CellWidth - 8, topLeft[1] + Dialog.CellHeight - 8,
                        Color.FromArgb(shade, shade, shade));
                    if (!_visSets.Contains(key))
                    {
                        continue;
                    }

                    var offset = Dialog.SelectedMarkRectOffset;
                    FillStandard(graphics,
                        topLeft[0] + offset[0], topLeft[1] + offset[1],
                        topLeft[0] + offset[2], topLeft[1] + offset[3], yellow);
                }
            }

            // The drawer sits behind the Filter Sets dialog, so its selected rows are hidden
            // while the dialog is open and must not cover dialog tile marks.
            for (var index = 0; index < _visSelectedRows.Length && !_visDialogOpen; index++)
            {
                var rows = Drawer.SetSelectedRowsRect;
                var top = rows[1] + (index * Drawer.SelectedRowPitch);
                FillStandard(graphics, rows[0], top, rows[2], top + Math.Max(1, rows[3] - rows[1]), blue);
            }

            for (var index = 0; index < Drawer.PartitionPoints.Count; index++)
            {
                if (!_visPartitions.Contains(index + 1))
                {
                    continue;
                }

                var point = Drawer.PartitionPoints[index];
                FillStandard(graphics,
                    point[0] - FilterProbe.SelectedButtonHalfWidth, point[1] - FilterProbe.SelectedButtonHalfHeight,
                    point[0] + FilterProbe.SelectedButtonHalfWidth, point[1] + FilterProbe.SelectedButtonHalfHeight, blue);
            }

            if (_visStuckActive || (_visApplied && !_visBlank))
            {
                var active = Drawer.ActiveProbeRect;
                FillStandard(graphics, active[0], active[1], active[2], active[3], blue);
            }

            if (_visDrawerOpen)
            {
                var point = Drawer.ClosePoint;
                FillStandard(graphics,
                    point[0] - FilterProbe.CloseButtonHalfWidth, point[1] - FilterProbe.CloseButtonHalfHeight,
                    point[0] + FilterProbe.CloseButtonHalfWidth, point[1] + FilterProbe.CloseButtonHalfHeight, red);
            }

            if (_visDialogOpen)
            {
                var point = Dialog.ClosePoint;
                FillStandard(graphics,
                    point[0] - FilterProbe.CloseButtonHalfWidth, point[1] - FilterProbe.CloseButtonHalfHeight,
                    point[0] + FilterProbe.CloseButtonHalfWidth, point[1] + FilterProbe.CloseButtonHalfHeight, red);
            }

            return frame;
        }

        public void Click(int[] standardPoint)
        {
            IgnoredClick(standardPoint);
            MarkChanged();
        }

        private bool IgnoredClick(int[] point)
        {
            if (DialogOpen)
            {
                if (Near(point, Dialog.ClosePoint))
                {
                    Actions.Add("dialogClose");
                    if (!IgnoreControls && !ShouldDrop("dialogClose")) DialogOpen = false;
                    return true;
                }

                if (Near(point, Dialog.ResetPoint))
                {
                    Actions.Add("dialogReset");
                    if (!IgnoreControls && !ShouldDrop("dialogReset")) SelectedSets.Clear();
                    return true;
                }

                if (Near(point, Dialog.ConfirmPoint))
                {
                    Actions.Add("confirm");
                    if (!IgnoreControls && !ShouldDrop("confirm"))
                    {
                        DialogOpen = false;
                        Applied = SelectedPartitions.Count > 0 || SelectedSets.Count > 0;
                        if (SelectedRowsDelayPolls > 0)
                        {
                            _selectedRowsVisible = false;
                            _selectedRowsPollsRemaining = SelectedRowsDelayPolls;
                        }
                        else
                        {
                            _selectedRowsVisible = true;
                            _selectedRowsPollsRemaining = 0;
                        }
                    }

                    return true;
                }

                foreach (var (row, column, key) in VisibleTiles(ScrollRow))
                {
                    var topLeft = CellTopLeft(row, column);
                    var center = new[]
                    {
                        topLeft[0] + (Dialog.CellWidth / 2),
                        topLeft[1] + (Dialog.CellHeight / 2),
                    };
                    if (Near(point, center))
                    {
                        Actions.Add($"tile:{key}");
                        if (!IgnoreControls && !ShouldDrop($"tile:{key}"))
                        {
                            if (!SelectedSets.Remove(key))
                            {
                                SelectedSets.Add(key);
                            }

                            if (ClickAlsoSelects.TryGetValue(key, out var alsoSelected) && !SelectedSets.Contains(alsoSelected))
                            {
                                SelectedSets.Add(alsoSelected);
                            }
                        }

                        return true;
                    }
                }

                Actions.Add("click:unknown-dialog");
                return true;
            }

            if (Near(point, Drawer.OpenPoint))
            {
                Actions.Add("open");
                if (!IgnoreControls && !ShouldDrop("open")) DrawerOpen = true;
                return true;
            }

            if (Near(point, Drawer.ClosePoint))
            {
                Actions.Add("close");
                if (!IgnoreControls && !ShouldDrop("close")) DrawerOpen = false;
                return true;
            }

            if (Near(point, Drawer.ResetPoint))
            {
                Actions.Add("reset");
                if (!IgnoreControls && !ShouldDrop("reset"))
                {
                    SelectedPartitions.Clear();
                    SelectedSets.Clear();
                    Applied = false;
                    _selectedRowsVisible = true;
                    _selectedRowsPollsRemaining = 0;
                }

                return true;
            }

            if (Near(point, Drawer.SetSelectPoint))
            {
                Actions.Add("setSelect");
                if (!IgnoreControls && !ShouldDrop("setSelect"))
                {
                    DialogOpen = true;
                    ScrollRow = 0;
                }

                return true;
            }

            for (var index = 0; index < Drawer.PartitionPoints.Count; index++)
            {
                if (Near(point, Drawer.PartitionPoints[index]))
                {
                    var partition = index + 1;
                    Actions.Add($"partition:{partition}");
                    if (!IgnoreControls && !ShouldDrop($"partition:{partition}") && !SelectedPartitions.Remove(partition))
                    {
                        SelectedPartitions.Add(partition);
                    }

                    return true;
                }
            }

            Actions.Add("click:unknown");
            return true;
        }

        private bool ShouldDrop(string action)
        {
            if (!DropNextClicks.TryGetValue(action, out var remaining) || remaining <= 0)
            {
                return false;
            }

            if (remaining == 1)
            {
                DropNextClicks.Remove(action);
            }
            else
            {
                DropNextClicks[action] = remaining - 1;
            }

            return true;
        }

        public void Wheel(int[] standardPoint, int delta)
        {
            Actions.Add($"wheel:{delta}");
            if (!IgnoreControls)
            {
                var maxScroll = Math.Max(0, Dialog.TotalRows - Dialog.VisibleRows);
                ScrollRow = delta > 0 ? Math.Max(0, ScrollRow - 1) : Math.Min(maxScroll, ScrollRow + 1);
            }

            MarkChanged();
        }

        public IReadOnlyList<Rectangle> FindNameLines(Bitmap frame, Rectangle standardNameRect) =>
            Array.Empty<Rectangle>();

        public int RecognizeCalls;

        public IReadOnlyList<string> Recognize(Bitmap frame, IReadOnlyList<Rectangle> standardRects)
        {
            RecognizeCalls++;
            var results = new List<string>();
            foreach (var rect in standardRects)
            {
                results.Add(Blank ? string.Empty : RecognizeOne(rect));
            }

            return results;
        }

        private string RecognizeOne(Rectangle rect)
        {
            if (_visDialogOpen)
            {
                foreach (var (row, column, key) in VisibleTiles(_visScrollRow))
                {
                    if (SameRect(rect, TileNameRect(row, column)))
                    {
                        return _catalogs.DiscSetName(key) ?? key;
                    }
                }
            }

            for (var index = 0; index < _visSelectedRows.Length; index++)
            {
                var rows = Drawer.SetSelectedRowsRect;
                var top = rows[1] + (index * Drawer.SelectedRowPitch);
                var rowRect = new Rectangle(rows[0], top, rows[2] - rows[0], Math.Max(1, rows[3] - rows[1]));
                if (SameRect(rect, rowRect))
                {
                    var key = _visSelectedRows[index];
                    return $"{_catalogs.DiscSetName(key) ?? key} - DEF×17";
                }
            }

            return string.Empty;
        }

        private IEnumerable<(int Row, int Column, string Key)> VisibleTiles(int scrollRow)
        {
            for (var row = 0; row < Dialog.VisibleRows; row++)
            {
                for (var column = 0; column < Dialog.Columns; column++)
                {
                    var index = ((scrollRow + row) * Dialog.Columns) + column;
                    if (index >= 0 && index < _keys.Count)
                    {
                        yield return (row, column, _keys[index]);
                    }
                }
            }
        }

        private int[] CellTopLeft(int row, int column)
        {
            return
            [
                Dialog.FirstCellCenter[0] - (Dialog.CellWidth / 2) + (column * Dialog.ColumnPitch),
                Dialog.FirstCellCenter[1] - (Dialog.CellHeight / 2) + (row * Dialog.RowPitch),
            ];
        }

        private Rectangle TileNameRect(int row, int column)
        {
            var topLeft = CellTopLeft(row, column);
            var offset = Dialog.NameRectOffset;
            return new Rectangle(
                topLeft[0] + offset[0],
                topLeft[1] + offset[1],
                offset[2] - offset[0],
                offset[3] - offset[1]);
        }

        private static bool SameRect(Rectangle rect, Rectangle expected)
        {
            return Math.Abs(rect.X - expected.X) <= 3
                && Math.Abs(rect.Y - expected.Y) <= 3
                && Math.Abs(rect.Width - expected.Width) <= 3
                && Math.Abs(rect.Height - expected.Height) <= 3;
        }

        private static bool Near(int[] a, int[] b)
        {
            return Math.Abs(a[0] - b[0]) <= 4 && Math.Abs(a[1] - b[1]) <= 4;
        }

        private static void FillStandard(Graphics graphics, int x1, int y1, int x2, int y2, Color color)
        {
            var sx = FrameWidth / 1920.0;
            var sy = FrameHeight / 1080.0;
            var left = (int)Math.Floor(x1 * sx);
            var top = (int)Math.Floor(y1 * sy);
            var right = (int)Math.Ceiling(x2 * sx);
            var bottom = (int)Math.Ceiling(y2 * sy);
            using var brush = new SolidBrush(color);
            graphics.FillRectangle(brush, left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
        }
    }

    private static async Task TestFilterController(GameCatalogs catalogs)
    {
        var profiles = ScanProfileFile.Load();
        var warehouse = profiles.ResolveRequired("warehouse-en-1920x1080");
        var agent = profiles.ResolveRequired("agent-en-1920x1080");

        // Warehouse: reset pre-existing filter, partitions before sets, verify, then close.
        var device = new FakeFilterDevice(FilterContext.Warehouse, warehouse, agent, catalogs);
        device.SeedActive("HormonePunk");
        var telemetry = new WaitTelemetry();
        var controller = new DriveDiscFilterController(device, warehouse, agent, catalogs, delay: device.DelayAsync, telemetry: telemetry);
        var applied = await controller.ApplyAsync(
            FilterContext.Warehouse,
            new[] { "WoodpeckerElectro", "MonumentOfTheStar" },
            new[] { 2, 1 },
            CancellationToken.None);
        AssertTrue(applied.Applied, $"warehouse filter applies: {applied.Message}");
        AssertTrue(applied.EmptyFilterVerified, "successful apply reports empty/verified state");
        AssertEqual("1,2", string.Join(",", device.SelectedPartitions.OrderBy(p => p)), "selected partitions");
        AssertEqual("MonumentOfTheStar,WoodpeckerElectro", string.Join(",", device.SelectedSets.OrderBy(s => s, StringComparer.Ordinal)), "selected sets sorted");
        AssertTrue(device.Applied, "filter is active after apply");
        AssertTrue(!device.DrawerOpen && !device.DialogOpen, "drawer and dialog closed after apply");
        AssertTrue(device.RegionCaptures.Count > 0, "controller probes use region captures");
        AssertTrue(
            device.RegionCaptures.All(region => region.Width * region.Height < FakeFilterDevice.FrameWidth * FakeFilterDevice.FrameHeight / 2),
            $"controller probe captures stay small (largest {device.RegionCaptures.Max(region => region.Width * region.Height)} px)");
        var openIndex = device.Actions.IndexOf("open");
        var resetIndex = device.Actions.IndexOf("reset");
        var firstPartitionIndex = device.Actions.FindIndex(a => a.StartsWith("partition:", StringComparison.Ordinal));
        var setSelectIndex = device.Actions.IndexOf("setSelect");
        var firstTileIndex = device.Actions.FindIndex(a => a.StartsWith("tile:", StringComparison.Ordinal));
        var confirmIndex = device.Actions.IndexOf("confirm");
        var closeIndex = device.Actions.LastIndexOf("close");
        AssertTrue(openIndex >= 0 && resetIndex > openIndex, "drawer opens before reset");
        AssertTrue(firstPartitionIndex > resetIndex, "partitions are selected after reset");
        AssertTrue(setSelectIndex > firstPartitionIndex, "sets dialog opens after partitions");
        AssertTrue(firstTileIndex > setSelectIndex, "set tiles are selected after dialog reset/top");
        AssertTrue(confirmIndex > firstTileIndex, "confirm happens after set selection");
        AssertTrue(closeIndex > confirmIndex, "drawer closes after confirm");
        AssertTrue(!device.Actions.Any(a => a == "tile:HormonePunk"), "pre-existing set was reset, not kept");

        AssertTrue(await controller.ResetAsync(FilterContext.Warehouse, CancellationToken.None), "reset verifies empty");
        AssertTrue(!device.Applied && device.SelectedSets.Count == 0 && device.SelectedPartitions.Count == 0, "reset clears partitions and sets");
        AssertTrue(!device.DrawerOpen && !device.DialogOpen, "drawer closed after reset");

        // All six partitions match every disc: no partition buttons are clicked.
        var allPartitionDevice = new FakeFilterDevice(FilterContext.Warehouse, warehouse, agent, catalogs);
        var allPartitionController = new DriveDiscFilterController(
            allPartitionDevice, warehouse, agent, catalogs, delay: allPartitionDevice.DelayAsync);
        var allPartitionsApplied = await allPartitionController.ApplyAsync(
            FilterContext.Warehouse,
            new[] { "WoodpeckerElectro" },
            new[] { 1, 2, 3, 4, 5, 6 },
            CancellationToken.None);
        AssertTrue(allPartitionsApplied.Applied, $"all-partitions request applies: {allPartitionsApplied.Message}");
        AssertEqual(0, allPartitionDevice.SelectedPartitions.Count, "all six partitions select none");
        AssertTrue(
            !allPartitionDevice.Actions.Any(a => a.StartsWith("partition:", StringComparison.Ordinal)),
            "all six partitions click no slot button");

        var observedWaits = telemetry.Snapshot();
        AssertTrue(
            observedWaits.Any(timing => timing.Action == "filter.drawer.open" && timing.Polls > 0 && !timing.TimedOut),
            "telemetry records the drawer-open wait with poll count");
        AssertTrue(
            observedWaits.Any(timing => timing.Action == "filter.partitions.select" && timing.Polls > 0),
            "telemetry records the partition-selection wait");
        AssertTrue(observedWaits.Any(timing => timing.Action == "filter.sets.select"), "telemetry records the set-selection wait");
        AssertTrue(observedWaits.All(timing => !timing.TimedOut), "successful apply records no timed-out wait");

        // All catalog sets (all-sets test): select every set across all dialog pages.
        var allDevice = new FakeFilterDevice(FilterContext.Agent, warehouse, agent, catalogs);
        var allController = new DriveDiscFilterController(allDevice, warehouse, agent, catalogs, delay: allDevice.DelayAsync)
        {
            SkipSelectedRowVerification = true,
        };
        var allKeys = catalogs.DiscSetNames.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
        var allApplied = await allController.ApplyAsync(FilterContext.Agent, allKeys, Array.Empty<int>(), CancellationToken.None);
        AssertTrue(allApplied.Applied, $"all-sets filter applies: {allApplied.Message}");
        AssertEqual(allKeys.Count, allDevice.SelectedSets.Count, "all catalog sets selected");
        AssertEqual(
            string.Join(",", allKeys),
            string.Join(",", allDevice.SelectedSets.OrderBy(key => key, StringComparer.Ordinal)),
            "selected sets equal the catalog");
        AssertTrue(await allController.ResetAsync(FilterContext.Agent, CancellationToken.None), "all-sets reset verifies empty");
        AssertEqual(0, allDevice.SelectedSets.Count, "all-sets reset clears every set");

        // Agent: set portion only, no partition clicks.
        var agentDevice = new FakeFilterDevice(FilterContext.Agent, warehouse, agent, catalogs);
        var agentController = new DriveDiscFilterController(agentDevice, warehouse, agent, catalogs, delay: agentDevice.DelayAsync);
        var agentApplied = await agentController.ApplyAsync(
            FilterContext.Agent, new[] { "WoodpeckerElectro" }, Array.Empty<int>(), CancellationToken.None);
        AssertTrue(agentApplied.Applied, $"agent filter applies: {agentApplied.Message}");
        AssertEqual("WoodpeckerElectro", string.Join(",", agentDevice.SelectedSets), "agent selected set");
        AssertTrue(!agentDevice.Actions.Any(a => a.StartsWith("partition:", StringComparison.Ordinal)), "agent never clicks partitions");
        AssertTrue(await agentController.ResetAsync(FilterContext.Agent, CancellationToken.None), "agent reset verifies empty");
        AssertTrue(!agentDevice.Applied, "agent filter cleared");

        // Agent Guides visible at the shared filter-button position: never click that point.
        var guidesDevice = new FakeFilterDevice(FilterContext.Agent, warehouse, agent, catalogs)
        {
            AgentGuidesVisible = true,
        };
        var guidesController = new DriveDiscFilterController(guidesDevice, warehouse, agent, catalogs, delay: guidesDevice.DelayAsync);
        var guidesApplied = await guidesController.ApplyAsync(
            FilterContext.Agent, new[] { "WoodpeckerElectro" }, Array.Empty<int>(), CancellationToken.None);
        AssertTrue(!guidesApplied.Applied, "Agent Guides blocks agent filter apply");
        AssertTrue(!guidesDevice.Actions.Contains("open"), "Agent Guides visible: drawer open was not clicked");
        AssertTrue(!guidesDevice.Actions.Contains("click:unknown"), "Agent Guides visible: no stray click");

        // No filter requested: reset path verifies empty and succeeds.
        var emptyDevice = new FakeFilterDevice(FilterContext.Warehouse, warehouse, agent, catalogs);
        var emptyController = new DriveDiscFilterController(emptyDevice, warehouse, agent, catalogs, delay: emptyDevice.DelayAsync);
        var noFilter = await emptyController.ApplyAsync(FilterContext.Warehouse, Array.Empty<string>(), Array.Empty<int>(), CancellationToken.None);
        AssertTrue(noFilter.Applied, $"empty request resets and succeeds: {noFilter.Message}");

        // Unknown set stops before any click.
        var unknownDevice = new FakeFilterDevice(FilterContext.Warehouse, warehouse, agent, catalogs);
        var unknownController = new DriveDiscFilterController(unknownDevice, warehouse, agent, catalogs, delay: unknownDevice.DelayAsync);
        var unknown = await unknownController.ApplyAsync(
            FilterContext.Warehouse, new[] { "TotallyUnknownSet" }, Array.Empty<int>(), CancellationToken.None);
        AssertTrue(!unknown.Applied, "unknown set fails");
        AssertTrue(!unknown.EmptyFilterVerified, "unknown set does not claim empty state");
        AssertEqual(0, unknownDevice.Actions.Count, "unknown set sends no clicks");

        // Apply failure on a dead device: reset cannot verify an active filter -> fallback forbidden.
        var stuckDevice = new FakeFilterDevice(FilterContext.Warehouse, warehouse, agent, catalogs)
        {
            IgnoreControls = true,
            StuckActive = true,
        };
        var stuckController = new DriveDiscFilterController(stuckDevice, warehouse, agent, catalogs, delay: stuckDevice.DelayAsync);
        var stuck = await stuckController.ApplyAsync(
            FilterContext.Warehouse, new[] { "WoodpeckerElectro" }, new[] { 1 }, CancellationToken.None);
        AssertTrue(!stuck.Applied, "stuck active filter fails apply");
        AssertTrue(!stuck.EmptyFilterVerified, "stuck active filter cannot verify empty state");

        // Apply failure on a blank screen: a blank capture is never trusted as a verified empty
        // filter state, so the unfiltered fallback is forbidden.
        var blankDevice = new FakeFilterDevice(FilterContext.Warehouse, warehouse, agent, catalogs) { Blank = true };
        var blankController = new DriveDiscFilterController(blankDevice, warehouse, agent, catalogs, delay: blankDevice.DelayAsync);
        var blank = await blankController.ApplyAsync(
            FilterContext.Warehouse, new[] { "WoodpeckerElectro" }, new[] { 1 }, CancellationToken.None);
        AssertTrue(!blank.Applied, "blank screen fails apply");
        AssertTrue(!blank.EmptyFilterVerified, "blank capture is not trusted as a verified empty filter");
        AssertTrue(!await blankController.ResetAsync(FilterContext.Warehouse, CancellationToken.None), "blank capture reset cannot verify empty");

        // Selected-set rows use the measured drawer pitch (58 px for 1920x1080); the old 47 px
        // pitch read rows 3 and 4 at the wrong band and failed verification.
        AssertEqual(58, warehouse.Filter!.Drawer.SelectedRowPitch, "warehouse selected-set row pitch");
        AssertEqual(58, agent.Filter!.Drawer.SelectedRowPitch, "agent selected-set row pitch");
        var rowLayout = await new DriveDiscFilterController(
            new FakeFilterDevice(FilterContext.Warehouse, warehouse, agent, catalogs),
            warehouse,
            agent,
            catalogs,
            delay: (_, _) => Task.CompletedTask).ApplyAsync(
                FilterContext.Warehouse,
                new[] { "ThornedRose", "WoodpeckerElectro", "PufferElectro", "InfernoMetal" },
                Array.Empty<int>(),
                CancellationToken.None);
        AssertTrue(rowLayout.Applied, $"four selected-set rows verify with the 58 px pitch: {rowLayout.Message}");

        // Slow UI: every state change stays invisible for a few probes; the event-driven waits
        // keep polling and still succeed without a fixed settle sleep.
        var slowDevice = new FakeFilterDevice(FilterContext.Warehouse, warehouse, agent, catalogs)
        {
            VisibleDelayPolls = 3,
        };
        var slowController = new DriveDiscFilterController(slowDevice, warehouse, agent, catalogs, delay: slowDevice.DelayAsync);
        var slowApplied = await slowController.ApplyAsync(
            FilterContext.Warehouse,
            new[] { "WoodpeckerElectro", "MonumentOfTheStar" },
            new[] { 2, 1 },
            CancellationToken.None);
        AssertTrue(slowApplied.Applied, $"slow UI filter applies: {slowApplied.Message}");
        AssertEqual("1,2", string.Join(",", slowDevice.SelectedPartitions.OrderBy(p => p)), "slow UI selected partitions");
        AssertEqual("MonumentOfTheStar,WoodpeckerElectro", string.Join(",", slowDevice.SelectedSets.OrderBy(s => s, StringComparer.Ordinal)), "slow UI selected sets");
        AssertTrue(slowDevice.DelayCalls > 0, $"slow UI state advanced through the injected delay ({slowDevice.DelayCalls} ticks)");
        AssertTrue(slowDevice.CaptureCalls > 20, $"slow UI was polled repeatedly ({slowDevice.CaptureCalls} captures)");

        // Selected-set rows can render after the drawer close button is already visible; row
        // verification must keep polling instead of failing on the first frame after Confirm.
        var rowLagDevice = new FakeFilterDevice(FilterContext.Agent, warehouse, agent, catalogs)
        {
            SelectedRowsDelayPolls = 5,
        };
        var rowLagController = new DriveDiscFilterController(rowLagDevice, warehouse, agent, catalogs, delay: rowLagDevice.DelayAsync);
        var rowLagApplied = await rowLagController.ApplyAsync(
            FilterContext.Agent,
            new[] { "BloodwingNocturne" },
            Array.Empty<int>(),
            CancellationToken.None);
        AssertTrue(rowLagApplied.Applied, $"delayed selected-set rows still verify: {rowLagApplied.Message}");
        AssertEqual("BloodwingNocturne", string.Join(",", rowLagDevice.SelectedSets), "delayed selected-set row remains selected");
        AssertTrue(rowLagDevice.DelayCalls >= 5, $"row verification polled through the render delay ({rowLagDevice.DelayCalls} ticks)");

        // A dropped Confirm or drawer Close click is re-sent when the state change is not observed.
        var droppedButtonDevice = new FakeFilterDevice(FilterContext.Agent, warehouse, agent, catalogs);
        droppedButtonDevice.DropNextClicks["confirm"] = 1;
        droppedButtonDevice.DropNextClicks["close"] = 1;
        var droppedButtonTelemetry = new WaitTelemetry();
        var droppedButtonController = new DriveDiscFilterController(
            droppedButtonDevice,
            warehouse,
            agent,
            catalogs,
            delay: droppedButtonDevice.DelayAsync,
            telemetry: droppedButtonTelemetry);
        var droppedButtonApplied = await droppedButtonController.ApplyAsync(
            FilterContext.Agent,
            new[] { "WoodpeckerElectro" },
            Array.Empty<int>(),
            CancellationToken.None);
        AssertTrue(droppedButtonApplied.Applied, $"dropped Confirm/Close clicks are repaired: {droppedButtonApplied.Message}");
        AssertEqual(2, droppedButtonDevice.Actions.Count(a => a == "confirm"), "dropped confirm click retried");
        AssertEqual(2, droppedButtonDevice.Actions.Count(a => a == "close"), "dropped close click retried");
        AssertTrue(
            droppedButtonTelemetry.Snapshot().Any(timing => timing.Action == "filter.dialog.confirm" && timing.TimedOut),
            "dropped confirm click records a timed-out wait before retry");
        AssertTrue(
            droppedButtonTelemetry.Snapshot().Any(timing => timing.Action == "filter.drawer.close" && timing.TimedOut),
            "dropped close click records a timed-out wait before retry");

        // UI that never catches up within the action timeout fails cleanly and falls back to reset.
        var stalledDevice = new FakeFilterDevice(FilterContext.Warehouse, warehouse, agent, catalogs)
        {
            VisibleDelayPolls = 1000,
        };
        var stalledTelemetry = new WaitTelemetry();
        var stalledController = new DriveDiscFilterController(stalledDevice, warehouse, agent, catalogs, delay: stalledDevice.DelayAsync, telemetry: stalledTelemetry);
        var stalled = await stalledController.ApplyAsync(
            FilterContext.Warehouse, new[] { "WoodpeckerElectro" }, new[] { 1 }, CancellationToken.None);
        AssertTrue(!stalled.Applied, "stalled UI fails apply");
        AssertTrue(stalled.EmptyFilterVerified, "stalled UI resets back to an empty filter");
        AssertTrue(stalledDevice.DelayCalls > 0, "stalled UI polls through the injected delay");
        AssertTrue(
            stalledTelemetry.Snapshot().Any(timing => timing.TimedOut),
            "stalled UI records a timed-out wait in telemetry");
        AssertTrue(
            stalledTelemetry.Snapshot().All(timing => timing.Action.StartsWith("filter.", StringComparison.Ordinal)),
            "filter telemetry actions are named");

        // Batched selections with dropped clicks: the first burst clicks every target, then only
        // the missed buttons are re-clicked. Buttons that did respond are never toggled again.
        var dropDevice = new FakeFilterDevice(FilterContext.Warehouse, warehouse, agent, catalogs);
        dropDevice.DropNextClicks["partition:2"] = 1;
        dropDevice.DropNextClicks["tile:BranchBladeSong"] = 1;
        var dropController = new DriveDiscFilterController(dropDevice, warehouse, agent, catalogs, delay: dropDevice.DelayAsync);
        var repaired = await dropController.ApplyAsync(
            FilterContext.Warehouse,
            new[] { "AstralVoice", "BloodwingNocturne", "BranchBladeSong" },
            new[] { 1, 2, 3 },
            CancellationToken.None);
        AssertTrue(repaired.Applied, $"dropped clicks are repaired: {repaired.Message}");
        AssertEqual("1,2,3", string.Join(",", dropDevice.SelectedPartitions.OrderBy(p => p)), "repaired partitions");
        AssertEqual(
            "AstralVoice,BloodwingNocturne,BranchBladeSong",
            string.Join(",", dropDevice.SelectedSets.OrderBy(s => s, StringComparer.Ordinal)),
            "repaired sets");
        AssertEqual(1, dropDevice.Actions.Count(a => a == "partition:1"), "partition 1 clicked once");
        AssertEqual(2, dropDevice.Actions.Count(a => a == "partition:2"), "partition 2 retried once");
        AssertEqual(1, dropDevice.Actions.Count(a => a == "partition:3"), "partition 3 clicked once");
        AssertEqual(1, dropDevice.Actions.Count(a => a == "tile:AstralVoice"), "tile AstralVoice clicked once");
        AssertEqual(1, dropDevice.Actions.Count(a => a == "tile:BloodwingNocturne"), "tile BloodwingNocturne clicked once");
        AssertEqual(2, dropDevice.Actions.Count(a => a == "tile:BranchBladeSong"), "tile BranchBladeSong retried once");

        var burstTileIndex = dropDevice.Actions.IndexOf("tile:AstralVoice");
        AssertEqual("tile:AstralVoice,tile:BloodwingNocturne,tile:BranchBladeSong",
            string.Join(",", dropDevice.Actions.Skip(burstTileIndex).Take(3)),
            "first page tiles are clicked as one burst");
        var burstPartitionIndex = dropDevice.Actions.FindIndex(a => a.StartsWith("partition:", StringComparison.Ordinal));
        AssertEqual("partition:1,partition:2,partition:3",
            string.Join(",", dropDevice.Actions.Skip(burstPartitionIndex).Take(3)),
            "partitions are clicked as one burst");

        // A tile that is already marked before its turn in the burst (here because clicking another
        // tile also selected it) is never clicked; only the still-unmarked tile is clicked.
        var alreadyMarkedDevice = new FakeFilterDevice(FilterContext.Warehouse, warehouse, agent, catalogs);
        alreadyMarkedDevice.ClickAlsoSelects["AstralVoice"] = "BloodwingNocturne";
        var alreadyMarkedController = new DriveDiscFilterController(alreadyMarkedDevice, warehouse, agent, catalogs, delay: alreadyMarkedDevice.DelayAsync);
        var alreadyMarked = await alreadyMarkedController.ApplyAsync(
            FilterContext.Warehouse,
            new[] { "AstralVoice", "BloodwingNocturne" },
            Array.Empty<int>(),
            CancellationToken.None);
        AssertTrue(alreadyMarked.Applied, $"already-marked tile apply succeeds: {alreadyMarked.Message}");
        AssertEqual(1, alreadyMarkedDevice.Actions.Count(a => a == "tile:AstralVoice"), "first tile is clicked once");
        AssertEqual(0, alreadyMarkedDevice.Actions.Count(a => a == "tile:BloodwingNocturne"), "already-marked tile is never re-clicked");
        AssertEqual(
            "AstralVoice,BloodwingNocturne",
            string.Join(",", alreadyMarkedDevice.SelectedSets.OrderBy(s => s, StringComparer.Ordinal)),
            "both sets end up selected");
        AssertTrue(await alreadyMarkedController.ResetAsync(FilterContext.Warehouse, CancellationToken.None), "already-marked tile reset verifies empty");

        // A click that is dropped every time is capped and fails cleanly.
        var deadClickDevice = new FakeFilterDevice(FilterContext.Warehouse, warehouse, agent, catalogs);
        deadClickDevice.DropNextClicks["partition:1"] = 100;
        var deadClickTelemetry = new WaitTelemetry();
        var deadClickController = new DriveDiscFilterController(
            deadClickDevice,
            warehouse,
            agent,
            catalogs,
            delay: deadClickDevice.DelayAsync,
            telemetry: deadClickTelemetry);
        var deadClick = await deadClickController.ApplyAsync(
            FilterContext.Warehouse,
            new[] { "AstralVoice" },
            new[] { 1 },
            CancellationToken.None);
        AssertTrue(!deadClick.Applied, "persistently dropped partition click fails apply");
        AssertTrue(deadClick.EmptyFilterVerified, "persistently dropped click resets back to an empty filter");
        AssertEqual(4, deadClickDevice.Actions.Count(a => a == "partition:1"), "partition click attempts are capped");
        AssertTrue(
            deadClickTelemetry.Snapshot().Any(timing => timing.Action == "filter.partitions.select" && timing.TimedOut),
            "persistent failure records the timed-out partition wait");
    }

    private sealed class FakeFilterActionSource : FakeActionSource, IWarehouseFilterSource
    {
        public FilterApplyResult ApplyResult = FilterApplyResult.Success("applied");
        public int ApplyCalls;
        public int ClearCalls;
        public bool FilterActive;
        public readonly List<(string[] Sets, int[] Partitions)> ApplyRequests = new();

        public FakeFilterActionSource(WarehouseScanReport report) : base(report)
        {
        }

        public override Task<WarehouseScanReport> ScanAsync(
            CancellationToken cancellationToken,
            Func<ScannedDisc, bool>? shouldStop = null,
            bool filtered = false,
            Func<ScannedDisc, CancellationToken, Task<bool>>? onScanned = null)
        {
            return base.ScanAsync(cancellationToken, shouldStop, filtered, onScanned);
        }

        public Task<FilterApplyResult> ApplyFilterAsync(
            IReadOnlyList<string> sets,
            IReadOnlyList<int> partitions,
            CancellationToken cancellationToken)
        {
            ApplyCalls++;
            ApplyRequests.Add((sets.ToArray(), partitions.ToArray()));
            if (ApplyResult.Applied)
            {
                FilterActive = true;
            }

            return Task.FromResult(ApplyResult);
        }

        public Task<bool> ClearFilterAsync(CancellationToken cancellationToken)
        {
            ClearCalls++;
            FilterActive = false;
            return Task.FromResult(true);
        }
    }

    private static async Task TestFilterExecutor(GameCatalogs catalogs)
    {
        _ = catalogs;
        var dto = MakeDisc("f1", substats: new[] { Sub("atk_", 1) });
        var report = new WarehouseScanReport(
            WarehouseScanFailure.None, null, 1, 3000, new[] { ScannedEntry(dto, 0, locked: false) });
        var instructions = new[]
        {
            new JobInstruction("f1", JobAction.Lock, dto, string.Empty),
            new JobInstruction("f2", JobAction.Lock, dto, string.Empty),
        };

        // Filter applied at batch start, scan receives filtered=true, cleared after the last instruction.
        var source = new FakeFilterActionSource(report);
        using (var executor = new WarehouseActionExecutor(source) { UseInGameFilters = true })
        {
            var first = await executor.ExecuteAsync(
                instructions[0], new InstructionExecutionContext("job-filter", 0, 2, false, instructions), CancellationToken.None);
            AssertEqual(InstructionOutcome.Success, first.Outcome, "first filtered instruction succeeds");
            AssertEqual(1, source.ApplyCalls, "filter applied once at batch start");
            AssertEqual("WoodpeckerElectro", string.Join(",", source.ApplyRequests[0].Sets), "applied sets union");
            AssertEqual("4", string.Join(",", source.ApplyRequests[0].Partitions), "applied partition union");
            AssertTrue(source.FilterActive, "filter stays active inside the batch");
            AssertEqual(1, source.ScanCalls, "batch scan cached");
            AssertEqual("True", string.Join(",", source.ScanFilteredFlags), "scan ran in filtered mode");
            AssertEqual(0, source.ClearCalls, "filter not cleared before batch end");

            var second = await executor.ExecuteAsync(
                instructions[1], new InstructionExecutionContext("job-filter", 1, 2, false, instructions), CancellationToken.None);
            AssertEqual(InstructionOutcome.NotFound, second.Outcome, "second instruction uses cached scan and cannot reuse the claimed tile");
            AssertEqual(1, source.ScanCalls, "one scan for the batch");
            AssertEqual(1, source.ApplyCalls, "no second filter apply inside batch");
            AssertEqual(1, source.ClearCalls, "filter cleared after the last instruction");
            AssertTrue(!source.FilterActive, "filter inactive after batch");
        }

        // Dry run skips filter changes entirely.
        var drySource = new FakeFilterActionSource(report);
        using (var executor = new WarehouseActionExecutor(drySource) { UseInGameFilters = true })
        {
            var dry = await executor.ExecuteAsync(
                new JobInstruction("f1", JobAction.Lock, dto, string.Empty),
                new InstructionExecutionContext("job-dry", 0, 1, true, new[] { new JobInstruction("f1", JobAction.Lock, dto, string.Empty) }),
                CancellationToken.None);
            AssertEqual(InstructionOutcome.UiError, dry.Outcome, "dry run verify-only result");
            AssertEqual(0, drySource.ApplyCalls, "dry run does not apply filter");
            AssertEqual(0, drySource.ClearCalls, "dry run does not clear filter");
            AssertEqual("False", string.Join(",", drySource.ScanFilteredFlags), "dry run scans unfiltered");
            AssertEqual(0, drySource.Keys.Count, "dry run presses no keys");
        }

        // Apply failure never falls back to scanning the whole unfiltered inventory, even when
        // the controller reset and verified the empty filter state.
        var fallbackSource = new FakeFilterActionSource(report)
        {
            ApplyResult = FilterApplyResult.Failed("dialog did not open", emptyFilterVerified: true),
        };
        using (var executor = new WarehouseActionExecutor(fallbackSource) { UseInGameFilters = true })
        {
            var single = new[] { new JobInstruction("f1", JobAction.Lock, dto, string.Empty) };
            var result = await executor.ExecuteAsync(
                single[0], new InstructionExecutionContext("job-apply-fail", 0, 1, false, single), CancellationToken.None);
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "failed filter apply -> ui_error");
            AssertEqual(5, fallbackSource.ApplyCalls, "apply retried up to the attempt cap");
            AssertEqual(0, fallbackSource.ScanCalls, "failed filter apply never scans unfiltered");
            AssertEqual(0, fallbackSource.ClearCalls, "failed apply needs no clear");
            AssertEqual(0, fallbackSource.Keys.Count, "no keys pressed after failed filter apply");
            AssertContains(result.Message ?? string.Empty, "filter", "ui_error mentions filter");
        }

        // Apply failure without verified empty reset: ui_error and no scan.
        var blockedSource = new FakeFilterActionSource(report)
        {
            ApplyResult = FilterApplyResult.Failed("dialog did not open", emptyFilterVerified: false),
        };
        using (var executor = new WarehouseActionExecutor(blockedSource) { UseInGameFilters = true })
        {
            var single = new[] { new JobInstruction("f1", JobAction.Lock, dto, string.Empty) };
            var result = await executor.ExecuteAsync(
                single[0], new InstructionExecutionContext("job-blocked", 0, 1, false, single), CancellationToken.None);
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "unverified empty filter -> ui_error");
            AssertEqual(5, blockedSource.ApplyCalls, "unverified empty apply retried up to the attempt cap");
            AssertEqual(0, blockedSource.ScanCalls, "partially filtered list is never scanned");
            AssertEqual(0, blockedSource.Keys.Count, "no keys pressed");
            AssertContains(result.Message ?? string.Empty, "filter", "ui_error mentions filter");
        }

        // Set-limit split: 5 sets with cap 4 -> two batches, two filtered scans, two applies and clears.
        var splitDiscs = new List<DiscDto>();
        var splitInstructions = new List<JobInstruction>();
        var entries = new List<ScannedDisc>();
        var setKeys = catalogs.DiscSetNames.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
        for (var i = 0; i < 5; i++)
        {
            var disc = MakeDisc($"split{i}", substats: new[] { Sub("atk_", 1) });
            disc.SetKey = setKeys[i];
            splitDiscs.Add(disc);
            splitInstructions.Add(new JobInstruction($"split{i}", JobAction.Lock, disc, string.Empty));
            entries.Add(ScannedEntry(disc, i, locked: false));
        }

        var splitReport = new WarehouseScanReport(WarehouseScanFailure.None, null, 5, 3000, entries);
        var splitSource = new FakeFilterActionSource(splitReport);
        using (var executor = new WarehouseActionExecutor(splitSource) { UseInGameFilters = true, MaxSelectedSets = 4 })
        {
            for (var i = 0; i < splitInstructions.Count; i++)
            {
                var result = await executor.ExecuteAsync(
                    splitInstructions[i],
                    new InstructionExecutionContext("job-split", i, splitInstructions.Count, false, splitInstructions),
                    CancellationToken.None);
                AssertEqual(InstructionOutcome.Success, result.Outcome, $"split instruction {i} succeeds");
            }

            AssertEqual(2, splitSource.ApplyCalls, "two batches -> two filter applies");
            AssertEqual(2, splitSource.ScanCalls, "two batches -> two scans");
            AssertEqual("True,True", string.Join(",", splitSource.ScanFilteredFlags), "both scans filtered");
            AssertEqual(2, splitSource.ClearCalls, "filter cleared after each batch");
            AssertTrue(!splitSource.FilterActive, "filter inactive after job");
            AssertEqual(4, splitSource.ApplyRequests[0].Sets.Length, "first batch capped at 4 sets");
            AssertEqual(1, splitSource.ApplyRequests[1].Sets.Length, "second batch holds the 5th set");
        }

        // JobEngine cleanup hook: an active batch filter is cleared when the job ends early.
        var cleanupSource = new FakeFilterActionSource(report);
        using (var executor = new WarehouseActionExecutor(cleanupSource) { UseInGameFilters = true })
        {
            _ = await executor.ExecuteAsync(
                instructions[0], new InstructionExecutionContext("job-clean", 0, 2, false, instructions), CancellationToken.None);
            AssertEqual(0, cleanupSource.ClearCalls, "batch still active");
            await executor.CleanupJobAsync("job-clean");
            AssertEqual(1, cleanupSource.ClearCalls, "cleanup clears the active filter");
            AssertTrue(!cleanupSource.FilterActive, "filter inactive after cleanup");
            await executor.CleanupJobAsync("job-clean");
            AssertEqual(1, cleanupSource.ClearCalls, "cleanup is idempotent");
        }
    }

    private static void TestWireJson()
    {
        var expectedStatuses = new Dictionary<InstructionStatus, string>
        {
            [InstructionStatus.Success] = "success",
            [InstructionStatus.AlreadyCorrect] = "already_correct",
            [InstructionStatus.NotFound] = "not_found",
            [InstructionStatus.OcrError] = "ocr_error",
            [InstructionStatus.UiError] = "ui_error",
            [InstructionStatus.Aborted] = "aborted",
        };
        foreach (var (status, wire) in expectedStatuses)
        {
            var json = JsonSerializer.Serialize(new InstructionResult { Id = "x", Status = status }, JsonDefaults.Wire);
            AssertContains(json, $"\"status\":\"{wire}\"", $"status {status}");
            AssertTrue(!json.Contains("message"), "null message omitted");
        }

        var summaryJson = JsonSerializer.Serialize(new ResultSummary
        {
            Total = 5, Success = 1, AlreadyCorrect = 1, NotFound = 1, Errors = 1, Aborted = 1,
        }, JsonDefaults.Wire);
        AssertContains(summaryJson, "\"total\":5", "summary total");
        AssertContains(summaryJson, "\"success\":1", "summary success");
        AssertContains(summaryJson, "\"already_correct\":1", "summary already_correct");
        AssertContains(summaryJson, "\"not_found\":1", "summary not_found");
        AssertContains(summaryJson, "\"errors\":1", "summary errors");
        AssertContains(summaryJson, "\"aborted\":1", "summary aborted");
        AssertTrue(!summaryJson.Contains("note"), "null note omitted");

        AssertEqual("{\"state\":\"idle\"}", JsonSerializer.Serialize(new JobStatusResponse(), JsonDefaults.Wire), "idle status");

        var running = JsonSerializer.Serialize(new JobStatusResponse
        {
            State = "running",
            JobId = "job1",
            Progress = new JobProgress { Completed = 1, Total = 3, Phase = "Lock d1" },
        }, JsonDefaults.Wire);
        AssertContains(running, "\"state\":\"running\"", "running state");
        AssertContains(running, "\"jobId\":\"job1\"", "running jobId");
        AssertContains(running, "\"completed\":1", "progress completed");
        AssertContains(running, "\"total\":3", "progress total");
        AssertContains(running, "\"phase\":\"Lock d1\"", "progress phase");
        AssertTrue(!running.Contains("summary"), "running omits summary");

        var health = JsonSerializer.Serialize(new HealthResponse { Enabled = true, Busy = false, GameAlive = true }, JsonDefaults.Wire);
        AssertContains(health, "\"status\":\"ok\"", "health status");
        AssertContains(health, "\"enabled\":true", "health enabled");
        AssertContains(health, "\"busy\":false", "health busy");
        AssertContains(health, "\"gameAlive\":true", "health gameAlive");

        // Deserialize the website's wire format (camelCase keys, string enum not present here).
        var parsed = JsonSerializer.Deserialize<LockRequest>(
            "{\"lock\":[{\"id\":\"d1\",\"setKey\":\"WoodpeckerElectro\",\"slotKey\":\"4\",\"rarity\":\"S\",\"level\":15,\"mainStatKey\":\"crit_\",\"substats\":[{\"key\":\"atk_\",\"upgrades\":2}],\"location\":\"\",\"lock\":false}],\"unlock\":[]}",
            JsonDefaults.Read);
        AssertTrue(parsed?.Lock is { Count: 1 }, "lock parsed");
        AssertEqual("d1", parsed!.Lock![0].Id, "id bound");
        AssertEqual("WoodpeckerElectro", parsed.Lock[0].SetKey, "setKey bound");
        AssertEqual(2, parsed.Lock[0].Substats![0].Upgrades, "upgrades bound");
        AssertEqual<bool?>(false, parsed.Lock[0].Lock, "lock bound");
    }

    private static void TestOriginPolicy()
    {
        var settings = new ManagerSettings();
        AssertEqual(8765, settings.Port, "default port");
        AssertTrue(settings.Enabled, "default enabled");
        AssertTrue(!settings.DryRun, "default dry-run off");

        AssertTrue(settings.IsOriginAllowed("http://localhost:3000"), "localhost any port");
        AssertTrue(settings.IsOriginAllowed("https://localhost"), "https localhost");
        AssertTrue(settings.IsOriginAllowed("http://127.0.0.1:5173"), "127.0.0.1");
        AssertTrue(settings.IsOriginAllowed("http://[::1]:5173"), "[::1]");
        AssertTrue(settings.IsOriginAllowed("https://pingwinekz.github.io"), "default site origin allowed");
        AssertTrue(!settings.IsOriginAllowed("https://pingwinekz.github.io.evil.example"), "default site lookalike denied");
        AssertTrue(!settings.IsOriginAllowed("https://evil.example"), "public origin denied by default");
        var missingOrigins = JsonSerializer.Deserialize<ManagerSettings>("{}", JsonDefaults.Settings)!;
        AssertTrue(missingOrigins.IsOriginAllowed("https://pingwinekz.github.io"), "missing AllowedOrigins keeps default site origin");
        AssertTrue(!settings.IsOriginAllowed("null"), "null origin denied");
        AssertTrue(!settings.IsOriginAllowed(""), "empty origin denied");
        AssertTrue(!settings.IsOriginAllowed("ftp://localhost"), "non-http scheme denied");
        AssertTrue(!settings.IsOriginAllowed("http://localhost.evil.example"), "lookalike host denied");
        AssertTrue(!settings.IsOriginAllowed("http://localhost/path"), "origin with path denied");
        AssertTrue(!settings.IsOriginAllowed("http://user@localhost:3000"), "origin with userinfo denied");

        AssertEqual("https://play.example.com", ManagerSettings.NormalizeOrigin("https://Play.Example.com/"), "normalize origin");
        AssertEqual("https://example.com", ManagerSettings.NormalizeOrigin("https://example.com:443/path"), "default port stripped");
        AssertEqual(
            "https://pingwinekz.github.io",
            ManagerSettings.NormalizeOrigin("https://pingwinekz.github.io/zenless-optimizer-0delay/"),
            "site URL reduces to its origin");
        settings.AllowedOrigins = new List<string> { "https://play.example.com/", "not a url" };
        settings.Normalize();
        AssertEqual(1, settings.AllowedOrigins.Count, "invalid configured origin dropped");
        AssertTrue(settings.IsOriginAllowed("https://play.example.com"), "configured origin allowed");
        AssertTrue(!settings.IsOriginAllowed("http://play.example.com"), "different scheme denied");
        AssertTrue(!settings.IsOriginAllowed("https://play.example.com:8443"), "different port denied");
    }

    private static void TestAppUpdate()
    {
        AssertTrue(AppUpdate.TryParseTagVersion("v0.2.0", out var tagVersion), "v tag parsed");
        AssertEqual(new Version(0, 2, 0), tagVersion, "v tag version");
        AssertTrue(AppUpdate.TryParseTagVersion("0.10", out var shortVersion), "short tag parsed");
        AssertEqual(new Version(0, 10, 0), shortVersion, "short tag version");
        AssertTrue(AppUpdate.TryParseTagVersion("v1.2.3-beta.1", out var preVersion), "prerelease tag parsed");
        AssertEqual(new Version(1, 2, 3), preVersion, "prerelease suffix ignored in version");
        AssertTrue(!AppUpdate.TryParseTagVersion("latest", out _), "non-version tag rejected");
        AssertTrue(!AppUpdate.TryParseTagVersion("", out _), "empty tag rejected");

        AssertTrue(AppUpdate.IsNewerVersion(new Version(0, 1, 0), new Version(0, 2, 0)), "newer minor version detected");
        AssertTrue(AppUpdate.IsNewerVersion(new Version(0, 1, 0), new Version(0, 1, 1)), "newer build version detected");
        AssertTrue(!AppUpdate.IsNewerVersion(new Version(0, 2, 0), new Version(0, 2, 0)), "same version is not newer");
        AssertTrue(!AppUpdate.IsNewerVersion(new Version(0, 2, 0), new Version(0, 1, 9)), "older version is not newer");

        AssertTrue(AppUpdate.IsPackageAsset("ZZZManager-0.1.0-win-x64.zip"), "package asset name accepted");
        AssertTrue(!AppUpdate.IsPackageAsset("ZZZManager-0.1.0-win-x64.zip.sha256"), "checksum asset is not the package");
        AssertTrue(!AppUpdate.IsPackageAsset("ZZZManager-0.1.0-linux-x64.zip"), "other platform rejected");

        const string releaseJson = """
        {
          "tag_name": "v0.2.0",
          "html_url": "https://github.com/pingwinekZ/ZZZ-Manager-0delay/releases/tag/v0.2.0",
          "draft": false,
          "prerelease": false,
          "assets": [
            { "name": "ZZZManager-0.2.0-win-x64.zip.sha256", "browser_download_url": "https://example.invalid/ZZZManager-0.2.0-win-x64.zip.sha256" },
            { "name": "ZZZManager-0.2.0-win-x64.zip", "browser_download_url": "https://example.invalid/ZZZManager-0.2.0-win-x64.zip" },
            { "name": "notes.txt", "browser_download_url": "https://example.invalid/notes.txt" }
          ]
        }
        """;
        var release = AppUpdate.ParseLatestRelease(releaseJson);
        AssertTrue(release is not null, "release parsed");
        AssertEqual(new Version(0, 2, 0), release!.Version, "release version");
        AssertEqual("ZZZManager-0.2.0-win-x64.zip", release.AssetName, "release asset name");
        AssertEqual("https://example.invalid/ZZZManager-0.2.0-win-x64.zip", release.DownloadUrl, "release download URL");
        AssertEqual("https://example.invalid/ZZZManager-0.2.0-win-x64.zip.sha256", release.ChecksumUrl, "release checksum URL");

        const string prereleaseJson = """
        { "tag_name": "v0.3.0", "draft": false, "prerelease": true, "assets": [ { "name": "ZZZManager-0.3.0-win-x64.zip", "browser_download_url": "https://example.invalid/a.zip" } ] }
        """;
        AssertTrue(AppUpdate.ParseLatestRelease(prereleaseJson) is null, "prerelease ignored");
        const string draftJson = """
        { "tag_name": "v0.3.0", "draft": true, "prerelease": false, "assets": [ { "name": "ZZZManager-0.3.0-win-x64.zip", "browser_download_url": "https://example.invalid/a.zip" } ] }
        """;
        AssertTrue(AppUpdate.ParseLatestRelease(draftJson) is null, "draft ignored");
        const string noAssetJson = """
        { "tag_name": "v0.3.0", "draft": false, "prerelease": false, "assets": [ { "name": "notes.txt", "browser_download_url": "https://example.invalid/notes.txt" } ] }
        """;
        AssertTrue(AppUpdate.ParseLatestRelease(noAssetJson) is null, "release without package asset ignored");
        AssertTrue(AppUpdate.ParseLatestRelease("not json") is null, "invalid JSON ignored");
        AssertTrue(AppUpdate.ParseLatestRelease(null) is null, "null JSON ignored");

        const string noChecksumJson = """
        { "tag_name": "v0.2.0", "draft": false, "prerelease": false, "assets": [ { "name": "ZZZManager-0.2.0-win-x64.zip", "browser_download_url": "https://example.invalid/a.zip" } ] }
        """;
        var noChecksum = AppUpdate.ParseLatestRelease(noChecksumJson);
        AssertTrue(noChecksum is not null && noChecksum.ChecksumUrl is null, "missing checksum asset leaves ChecksumUrl null");

        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        AssertEqual(hash, AppUpdate.ParseSha256(hash + "  ZZZManager-0.2.0-win-x64.zip"), "checksum file parsed");
        AssertEqual(hash, AppUpdate.ParseSha256("SHA256: " + hash.ToUpperInvariant()), "uppercase checksum parsed and lowered");
        AssertTrue(AppUpdate.ParseSha256("no hash here") is null, "invalid checksum rejected");
        AssertTrue(AppUpdate.HashesMatch(hash, hash.ToUpperInvariant()), "hash compare ignores case");
        AssertTrue(!AppUpdate.HashesMatch(hash, new string('0', 64)), "different hash rejected");
        AssertTrue(!AppUpdate.HashesMatch(null, hash), "missing expected hash rejected");

        var settings = new ManagerSettings();
        AssertTrue(settings.AutoUpdate, "AutoUpdate defaults to true");
        var loaded = JsonSerializer.Deserialize<ManagerSettings>(
            JsonSerializer.Serialize(new ManagerSettings { AutoUpdate = false }, JsonDefaults.Settings),
            JsonDefaults.Settings)!;
        AssertTrue(!loaded.AutoUpdate, "AutoUpdate round-trips through settings JSON");
        var missing = JsonSerializer.Deserialize<ManagerSettings>("{}", JsonDefaults.Settings)!;
        AssertTrue(missing.AutoUpdate, "missing AutoUpdate keeps the default on");
    }

    private static void TestDefaultCaptureMode()
    {
        AssertEqual(CaptureMode.Gdi, new ScanOptions().CaptureMode, "default capture mode");
    }

    private static void TestFailureDiagnostics()
    {
        var temp = Path.Combine(Path.GetTempPath(), "zzzmanager-diag-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var telemetry = new WaitTelemetry();
            telemetry.Record("filter.drawer.open", 123, 4, timedOut: false);
            telemetry.Record("filter.partitions.select", 2000, 80, timedOut: true);
            var telemetryMessages = new List<string>();
            telemetry.Log = telemetryMessages.Add;
            telemetry.Record("tune.results.departure", 450, 4, timedOut: false);
            AssertTrue(
                telemetryMessages.Any(message => message.Contains("tune.results.departure", StringComparison.Ordinal)
                    && message.Contains("450 ms", StringComparison.Ordinal)),
                "telemetry formats observed latency on its log sink");

            var diagnostics = new FailureDiagnostics
            {
                Directory = Path.Combine(temp, "diagnostics"),
                ProcessName = "NoSuchGameProcess",
                WaitTelemetry = telemetry,
            };
            var messages = new List<string>();
            diagnostics.Log += message => messages.Add(message);
            diagnostics.AddLog("first recent log line");
            diagnostics.AddLog("second recent log line");
            diagnostics.CaptureScreenshot = () => new Bitmap(8, 8);

            var instruction = new JobInstruction("bad-1", JobAction.Lock, MakeDisc("bad-1"), string.Empty);
            diagnostics.CaptureFailure(new InstructionFailureContext(
                "job-123", 1, 3, false, instruction, InstructionExecutionResult.UiError("panel mismatch")));

            var files = Directory.GetFiles(diagnostics.Directory);
            AssertTrue(files.Any(file => file.EndsWith(".png", StringComparison.OrdinalIgnoreCase)), "failure screenshot saved");
            AssertTrue(files.Any(file => file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)), "failure state saved");
            AssertTrue(files.Any(file => file.EndsWith(".log", StringComparison.OrdinalIgnoreCase)), "failure log saved");
            var state = File.ReadAllText(files.Single(file => file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)));
            AssertContains(state, "\"status\": \"ui_error\"", "state status");
            AssertContains(state, "panel mismatch", "state message");
            AssertContains(state, "bad-1", "state instruction id");
            AssertContains(state, "\"observedLatencies\"", "state includes observed latency list");
            AssertContains(state, "\"action\": \"filter.drawer.open\"", "state records drawer wait action");
            AssertContains(state, "\"elapsedMs\": 123", "state records observed latency ms");
            AssertContains(state, "\"polls\": 80", "state records observed poll count");
            AssertContains(state, "\"timedOut\": true", "state records wait timeout flag");
            var shortLog = File.ReadAllText(files.Single(file => file.EndsWith(".log", StringComparison.OrdinalIgnoreCase)));
            AssertContains(shortLog, "first recent log line", "short log first line");
            AssertContains(shortLog, "second recent log line", "short log second line");
            AssertContains(shortLog, "Observed wait latencies", "short log includes latency section");
            AssertContains(shortLog, "wait filter.partitions.select: observed 2000 ms in 80 poll(s) (timeout)", "short log includes timeout wait line");
            AssertTrue(messages.Any(message => message.Contains("Failure details saved", StringComparison.Ordinal)), "save log message");

            // OCR failures save state and log even when no game window is available for a screenshot.
            diagnostics.CaptureScreenshot = null;
            diagnostics.CaptureFailure(new InstructionFailureContext(
                "job-124", 0, 1, true, instruction, InstructionExecutionResult.OcrError("unreadable panel")));
            var allFiles = Directory.GetFiles(diagnostics.Directory);
            var ocrStatePath = allFiles
                .Where(file => file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .First();
            var ocrState = File.ReadAllText(ocrStatePath);
            AssertContains(ocrState, "\"status\": \"ocr_error\"", "ocr state status");
            AssertContains(ocrState, "\"screenshotError\":", "ocr screenshot error recorded");
            AssertTrue(allFiles.Count(file => file.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) >= 2, "ocr log saved");

            // Success does not create diagnostics.
            var beforeSuccess = Directory.GetFiles(diagnostics.Directory).Length;
            diagnostics.CaptureFailure(new InstructionFailureContext(
                "job-125", 0, 1, false, instruction, InstructionExecutionResult.Success()));
            AssertEqual(beforeSuccess, Directory.GetFiles(diagnostics.Directory).Length, "success creates no diagnostics");

            var zip = Path.Combine(temp, "export.zip");
            var exported = diagnostics.ExportBundle(zip);
            AssertEqual(zip, exported, "export path");
            using var archive = ZipFile.OpenRead(zip);
            var entries = archive.Entries.Select(entry => entry.FullName).ToList();
            AssertTrue(entries.Any(entry => entry.StartsWith("diagnostics/", StringComparison.Ordinal) && entry.EndsWith(".json", StringComparison.OrdinalIgnoreCase)), "zip has diagnostics state");
            AssertTrue(entries.Contains("summary.txt"), "zip has summary");
        }
        finally
        {
            try
            {
                if (Directory.Exists(temp))
                {
                    Directory.Delete(temp, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    private static async Task TestJobFailureHook()
    {
        using var host = TestHost.Start((instruction, context, ct) => Task.FromResult(
            instruction.Id == "bad"
                ? InstructionExecutionResult.OcrError("unreadable panel")
                : InstructionExecutionResult.Success()));
        var failures = new List<InstructionFailureContext>();
        host.Engine.InstructionFailed += failure =>
        {
            lock (failures)
            {
                failures.Add(failure);
            }
        };

        var post = await SendAsync(host.Http, HttpMethod.Post, "/lock", LockJson(MakeDisc("bad")));
        AssertEqual(202, post.Status, $"failed job accepted ({post.Body})");
        using var accepted = JsonDocument.Parse(post.Body);
        var jobId = accepted.RootElement.GetProperty("jobId").GetString()!;
        await WaitForCompletedAsync(host.Http, jobId);
        AssertEqual(1, failures.Count, "failure hook called once");
        AssertEqual(jobId, failures[0].JobId, "failure job id");
        AssertEqual(0, failures[0].Index, "failure index");
        AssertEqual(1, failures[0].Total, "failure total");
        AssertEqual(false, failures[0].DryRun, "failure dry run");
        AssertEqual("bad", failures[0].Instruction.Id, "failure instruction id");
        AssertEqual(InstructionOutcome.OcrError, failures[0].Result.Outcome, "failure outcome");
        AssertEqual("unreadable panel", failures[0].Result.Message ?? string.Empty, "failure message");

        var ok = await SendAsync(host.Http, HttpMethod.Post, "/lock", LockJson(MakeDisc("ok")));
        AssertEqual(202, ok.Status, $"ok job accepted ({ok.Body})");
        using var acceptedOk = JsonDocument.Parse(ok.Body);
        await WaitForCompletedAsync(host.Http, acceptedOk.RootElement.GetProperty("jobId").GetString()!);
        AssertEqual(1, failures.Count, "success does not trigger failure hook");
    }

    // ---------------------------------------------------------------------------------------------
    // Server + engine tests
    // ---------------------------------------------------------------------------------------------

    private sealed class TestHost : IDisposable
    {
        public ManagerSettings Settings { get; }
        public JobEngine Engine { get; }
        public ManagerServer Server { get; }
        public HttpClient Http { get; }

        private TestHost(
            ManagerSettings settings,
            IInstructionExecutor executor,
            Func<bool>? gameAlive,
            Func<bool, HealthCapabilities>? capabilityProbe)
        {
            Settings = settings;
            Engine = new JobEngine(executor, GameCatalogs.LoadDefault(), settings);
            Server = new ManagerServer(Engine, settings, gameAlive ?? (() => true), capabilityProbe);
            Http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(10),
            };
        }

        public static TestHost Start(
            Func<JobInstruction, InstructionExecutionContext, CancellationToken, Task<InstructionExecutionResult>> handler,
            Func<bool>? gameAlive = null,
            Action<ManagerSettings>? configure = null,
            Func<bool, HealthCapabilities>? capabilityProbe = null)
        {
            var settings = new ManagerSettings { Port = 0 };
            configure?.Invoke(settings);
            var host = new TestHost(settings, new DelegateExecutor(handler), gameAlive, capabilityProbe);
            host.Server.Start();
            host.Http.BaseAddress = new Uri($"http://127.0.0.1:{host.Server.Port}");
            return host;
        }

        public void Dispose()
        {
            Http.Dispose();
            Server.Dispose();
            Engine.Dispose();
        }
    }

    private sealed class DelegateExecutor : IInstructionExecutor
    {
        private readonly Func<JobInstruction, InstructionExecutionContext, CancellationToken, Task<InstructionExecutionResult>> _handler;

        public DelegateExecutor(Func<JobInstruction, InstructionExecutionContext, CancellationToken, Task<InstructionExecutionResult>> handler)
        {
            _handler = handler;
        }

        public Task<InstructionExecutionResult> ExecuteAsync(
            JobInstruction instruction,
            InstructionExecutionContext context,
            CancellationToken cancellationToken)
        {
            return _handler(instruction, context, cancellationToken);
        }
    }

    private static async Task TestServerBasics()
    {
        using var host = TestHost.Start((instruction, context, ct) =>
            Task.FromResult(InstructionExecutionResult.Success()));

        // Plain request (no Origin) is allowed.
        var health = await GetJsonAsync(host.Http, "/health");
        AssertEqual("ok", health.GetProperty("status").GetString(), "health status");
        AssertEqual(true, health.GetProperty("enabled").GetBoolean(), "health enabled");
        AssertEqual(false, health.GetProperty("busy").GetBoolean(), "health busy");
        AssertEqual(true, health.GetProperty("gameAlive").GetBoolean(), "health gameAlive");

        // Capability health: per-action supported/ready flags for tune and upgrade.
        var capabilities = health.GetProperty("capabilities");
        AssertEqual(false, capabilities.GetProperty("dryRun").GetBoolean(), "capabilities dryRun");
        AssertEqual(true, capabilities.GetProperty("ocrReady").ValueKind is JsonValueKind.True or JsonValueKind.False, "capabilities ocrReady flag");
        var tuneCap = capabilities.GetProperty("tune");
        var upgradeCap = capabilities.GetProperty("upgrade");
        AssertEqual(true, tuneCap.GetProperty("supported").GetBoolean(), "tune capability supported");
        AssertEqual(true, upgradeCap.GetProperty("supported").GetBoolean(), "upgrade capability supported");
        AssertTrue(tuneCap.TryGetProperty("ready", out var tuneReady) && tuneReady.ValueKind is JsonValueKind.True or JsonValueKind.False, "tune capability ready flag");
        AssertTrue(upgradeCap.TryGetProperty("ready", out var upgradeReady) && upgradeReady.ValueKind is JsonValueKind.True or JsonValueKind.False, "upgrade capability ready flag");
        AssertEqual(true, capabilities.GetProperty("dismantleDiscarded").GetProperty("supported").GetBoolean(), "dismantleDiscarded capability supported");

        // Allowed CORS origin echoes the header and allows private network.
        var allowed = await SendAsync(host.Http, HttpMethod.Get, "/health", origin: "http://localhost:5173");
        AssertEqual(200, allowed.Status, "allowed health status");
        AssertEqual("http://localhost:5173", allowed.AllowOrigin, "echo ACAO");
        AssertContains(allowed.AllowMethods ?? "", "POST", "allow methods");
        AssertContains(allowed.AllowHeaders ?? "", "Content-Type", "allow headers");
        AssertEqual("true", allowed.AllowPrivateNetwork, "allow private network");

        // Disallowed origin -> 403 with no CORS headers.
        var blocked = await SendAsync(host.Http, HttpMethod.Get, "/health", origin: "https://evil.example");
        AssertEqual(403, blocked.Status, "blocked origin status");
        AssertContains(blocked.Body, "Origin not allowed", "blocked origin error");
        AssertEqual<string?>(null, blocked.AllowOrigin, "no ACAO for blocked origin");

        // DNS rebinding defence: non-loopback Host headers are rejected; loopback Hosts pass.
        var badHost = await SendAsync(host.Http, HttpMethod.Get, "/health", host: "evil.example");
        AssertEqual(403, badHost.Status, "non-loopback Host blocked");
        AssertContains(badHost.Body, "Host not allowed", "blocked Host error");
        var localHost = await SendAsync(host.Http, HttpMethod.Get, "/health", host: $"localhost:{host.Server.Port}");
        AssertEqual(200, localHost.Status, "localhost Host allowed");
        var loopbackHost = await SendAsync(host.Http, HttpMethod.Get, "/health", host: $"127.0.0.1:{host.Server.Port}");
        AssertEqual(200, loopbackHost.Status, "127.0.0.1 Host allowed");

        // Preflight OPTIONS for an allowed origin.
        var preflight = await SendAsync(
            host.Http,
            HttpMethod.Options,
            "/lock",
            origin: "https://site.example",
            headers: new[]
            {
                ("Access-Control-Request-Method", "POST"),
                ("Access-Control-Request-Headers", "content-type"),
                ("Access-Control-Request-Private-Network", "true"),
            });
        AssertEqual(403, preflight.Status, "unknown origin preflight blocked");
        var okPreflight = await SendAsync(
            host.Http,
            HttpMethod.Options,
            "/lock",
            origin: "http://127.0.0.1:8080",
            headers: new[]
            {
                ("Access-Control-Request-Method", "POST"),
                ("Access-Control-Request-Headers", "content-type"),
            });
        AssertEqual(204, okPreflight.Status, "preflight 204");
        AssertEqual("http://127.0.0.1:8080", okPreflight.AllowOrigin, "preflight ACAO");
        AssertContains(okPreflight.AllowMethods ?? "", "POST", "preflight methods");
        AssertEqual("true", okPreflight.AllowPrivateNetwork, "preflight private network");

        // Idle status + result errors.
        var status = await GetJsonAsync(host.Http, "/status");
        AssertEqual("idle", status.GetProperty("state").GetString(), "idle state");
        AssertEqual(404, (await SendAsync(host.Http, HttpMethod.Get, "/result?jobId=missing")).Status, "unknown job 404");
        AssertEqual(400, (await SendAsync(host.Http, HttpMethod.Get, "/result")).Status, "missing jobId 400");
    }

    private static async Task TestMinMaxIndicator()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = TestHost.Start(async (instruction, context, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return InstructionExecutionResult.Success();
        });

        AssertEqual(false, host.Engine.IsIndicatorActive, "indicator idle before any job");

        // Explicit min-max session start keeps the indicator active while idle, and release hides it.
        var start = await SendAsync(host.Http, HttpMethod.Post, "/minmax", "{\"active\":true}");
        AssertEqual(200, start.Status, $"min-max start status ({start.Body})");
        AssertContains(start.Body, "\"active\":true", "min-max start response");
        AssertEqual(true, host.Engine.IsIndicatorActive, "indicator held during min-max pause");
        var stop = await SendAsync(host.Http, HttpMethod.Post, "/minmax", "{\"active\":false}");
        AssertEqual(200, stop.Status, $"min-max stop status ({stop.Body})");
        AssertContains(stop.Body, "\"active\":false", "min-max stop response");
        AssertEqual(false, host.Engine.IsIndicatorActive, "indicator released by min-max stop");

        var missingActive = await SendAsync(host.Http, HttpMethod.Post, "/minmax", "{}");
        AssertEqual(400, missingActive.Status, "min-max missing active 400");
        var badJson = await SendAsync(host.Http, HttpMethod.Post, "/minmax", "not json");
        AssertEqual(400, badJson.Status, "min-max bad JSON 400");
        AssertEqual(405, (await SendAsync(host.Http, HttpMethod.Get, "/minmax")).Status, "min-max GET 405");

        // A job flagged minMax keeps the indicator on after completion so the next job can follow.
        var minMaxPost = await SendAsync(
            host.Http,
            HttpMethod.Post,
            "/lock",
            JsonSerializer.Serialize(new LockRequest
            {
                Lock = new() { MakeDisc("mm1") },
                MinMax = true,
            }));
        AssertEqual(202, minMaxPost.Status, $"min-max job accepted ({minMaxPost.Body})");
        using (var accepted = JsonDocument.Parse(minMaxPost.Body))
        {
            var jobId = accepted.RootElement.GetProperty("jobId").GetString()!;
            gate.SetResult();
            await WaitForCompletedAsync(host.Http, jobId);
        }

        AssertEqual(true, host.Engine.IsIndicatorActive, "min-max job holds indicator between jobs");
        var release = await SendAsync(host.Http, HttpMethod.Post, "/minmax", "{\"active\":false}");
        AssertEqual(200, release.Status, $"min-max release status ({release.Body})");
        AssertEqual(false, host.Engine.IsIndicatorActive, "released after min-max job");

        // A normal job must not revive the hold.
        var normal = await SendAsync(host.Http, HttpMethod.Post, "/lock", LockJson(MakeDisc("n1")));
        AssertEqual(202, normal.Status, $"normal job accepted ({normal.Body})");
        using (var accepted = JsonDocument.Parse(normal.Body))
        {
            var jobId = accepted.RootElement.GetProperty("jobId").GetString()!;
            await WaitForCompletedAsync(host.Http, jobId);
        }

        AssertEqual(false, host.Engine.IsIndicatorActive, "normal job does not hold indicator");
    }

    private static async Task TestLockJobLifecycle()
    {
        var seen = new List<(JobInstruction Instruction, InstructionExecutionContext Context)>();
        var outcomes = new Dictionary<string, InstructionExecutionResult>
        {
            ["id1"] = InstructionExecutionResult.Success(),
            ["id2"] = InstructionExecutionResult.AlreadyCorrect(),
            ["id3"] = InstructionExecutionResult.NotFound("not in storage"),
            ["id4"] = InstructionExecutionResult.OcrError("unreadable"),
            ["id5"] = InstructionExecutionResult.UiError("panel mismatch"),
        };
        using var host = TestHost.Start((instruction, context, ct) =>
        {
            lock (seen)
            {
                seen.Add((instruction, context));
            }

            return Task.FromResult(outcomes[instruction.Id]);
        });

        var lockDiscs = new[] { MakeDisc("id1"), MakeDisc("id2"), MakeDisc("id3") };
        var unlockDiscs = new[] { MakeDisc("id4"), MakeDisc("id5") };
        var post = await SendAsync(host.Http, HttpMethod.Post, "/lock", LockJson(lockDiscs, unlockDiscs), origin: "http://localhost:4000");
        AssertEqual(202, post.Status, $"lock accepted ({post.Body})");
        AssertContains(post.Body, "\"jobId\":", "accepted jobId");
        AssertContains(post.Body, "\"total\":5", "accepted total");

        using var accepted = JsonDocument.Parse(post.Body);
        var jobId = accepted.RootElement.GetProperty("jobId").GetString()!;
        AssertTrue(jobId.Length > 0, "jobId non-empty");

        var completed = await WaitForCompletedAsync(host.Http, jobId);
        var summary = completed.GetProperty("summary");
        AssertEqual(5, summary.GetProperty("total").GetInt32(), "summary total");
        AssertEqual(1, summary.GetProperty("success").GetInt32(), "summary success");
        AssertEqual(1, summary.GetProperty("already_correct").GetInt32(), "summary already_correct");
        AssertEqual(1, summary.GetProperty("not_found").GetInt32(), "summary not_found");
        AssertEqual(2, summary.GetProperty("errors").GetInt32(), "summary errors");
        AssertEqual(0, summary.GetProperty("aborted").GetInt32(), "summary aborted");

        var resultReply = await SendAsync(host.Http, HttpMethod.Get, $"/result?jobId={Uri.EscapeDataString(jobId)}");
        AssertEqual(200, resultReply.Status, "result status");
        using var resultDoc = JsonDocument.Parse(resultReply.Body);
        var results = resultDoc.RootElement.GetProperty("results");
        AssertEqual(5, results.GetArrayLength(), "results count");
        string[] expectedIds = { "id1", "id2", "id3", "id4", "id5" };
        string[] expectedStatuses = { "success", "already_correct", "not_found", "ocr_error", "ui_error" };
        for (var i = 0; i < expectedIds.Length; i++)
        {
            AssertEqual(expectedIds[i], results[i].GetProperty("id").GetString(), $"result[{i}].id");
            AssertEqual(expectedStatuses[i], results[i].GetProperty("status").GetString(), $"result[{i}].status");
        }

        AssertEqual("not in storage", results[2].GetProperty("message").GetString(), "not_found message");
        AssertTrue(!results[0].TryGetProperty("message", out _), "null message omitted");

        // Executor saw lock instructions then unlock instructions with sequential context.
        AssertEqual(5, seen.Count, "executor call count");
        AssertEqual(JobAction.Lock, seen[0].Instruction.Action, "action 0");
        AssertEqual(JobAction.Unlock, seen[3].Instruction.Action, "action 3");
        AssertEqual("id4", seen[3].Instruction.Id, "unlock id");
        for (var i = 0; i < seen.Count; i++)
        {
            AssertEqual(jobId, seen[i].Context.JobId, "context jobId");
            AssertEqual(i, seen[i].Context.Index, "context index");
            AssertEqual(5, seen[i].Context.Total, "context total");
            AssertEqual(false, seen[i].Context.DryRun, "context dry-run");
        }

        // Status stays completed for the last job.
        var statusAfter = await GetJsonAsync(host.Http, "/status");
        AssertEqual("completed", statusAfter.GetProperty("state").GetString(), "completed state visible");
        AssertEqual(jobId, statusAfter.GetProperty("jobId").GetString(), "completed jobId");
    }

    private static async Task TestMergedTriageJobLifecycle()
    {
        var seen = new List<(JobAction Action, string Id)>();
        using var host = TestHost.Start((instruction, context, ct) =>
        {
            lock (seen)
            {
                seen.Add((instruction.Action, instruction.Id));
            }

            return Task.FromResult(InstructionExecutionResult.Success());
        });

        var merged = new LockRequest
        {
            Lock = new() { MakeDisc("m1") },
            Unlock = new() { MakeDisc("m2") },
            Dismantle = new() { MakeDisc("m3", locked: false) },
            Unmark = new() { MakeDisc("m4") },
        };
        var post = await SendAsync(host.Http, HttpMethod.Post, "/lock", JsonSerializer.Serialize(merged));
        AssertEqual(202, post.Status, $"merged triage accepted ({post.Body})");
        using var accepted = JsonDocument.Parse(post.Body);
        AssertEqual(4, accepted.RootElement.GetProperty("total").GetInt32(), "merged triage total");
        var jobId = accepted.RootElement.GetProperty("jobId").GetString()!;
        await WaitForCompletedAsync(host.Http, jobId);
        AssertEqual(
            "Lock:m1,Unlock:m2,Dismantle:m3,Unmark:m4",
            string.Join(",", seen.Select(entry => $"{entry.Action}:{entry.Id}")),
            "merged triage instruction order");

        var duplicate = new LockRequest
        {
            Lock = new() { MakeDisc("same") },
            Dismantle = new() { MakeDisc("same") },
        };
        var duplicateReply = await SendAsync(host.Http, HttpMethod.Post, "/lock", JsonSerializer.Serialize(duplicate));
        AssertEqual(400, duplicateReply.Status, "duplicate id across merged lists rejected");
        AssertContains(duplicateReply.Body, "duplicate instruction id", "duplicate id message");
    }

    private static async Task TestBusyAndProgress()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = TestHost.Start(async (instruction, context, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return InstructionExecutionResult.Success();
        });

        var post = await SendAsync(host.Http, HttpMethod.Post, "/dismantle", DismantleJson(MakeDisc("d1"), MakeDisc("d2")));
        AssertEqual(202, post.Status, $"dismantle accepted ({post.Body})");
        using var accepted = JsonDocument.Parse(post.Body);
        var jobId = accepted.RootElement.GetProperty("jobId").GetString()!;

        var running = await WaitForRunningAsync(host.Http);
        AssertEqual(jobId, running.GetProperty("jobId").GetString(), "running jobId");
        var progress = running.GetProperty("progress");
        AssertEqual(2, progress.GetProperty("total").GetInt32(), "progress total");

        var health = await GetJsonAsync(host.Http, "/health");
        AssertEqual(true, health.GetProperty("busy").GetBoolean(), "health busy during job");

        var second = await SendAsync(host.Http, HttpMethod.Post, "/lock", LockJson(MakeDisc("l1")));
        AssertEqual(409, second.Status, "busy rejects new job");
        AssertContains(second.Body, "busy", "busy error body");
        var secondDismantle = await SendAsync(host.Http, HttpMethod.Post, "/dismantle", DismantleJson(MakeDisc("d3")));
        AssertEqual(409, secondDismantle.Status, "busy rejects dismantle");

        gate.SetResult(true);
        await WaitForCompletedAsync(host.Http, jobId);
        var result = await GetJsonAsync(host.Http, $"/result?jobId={jobId}");
        AssertEqual(2, result.GetProperty("summary").GetProperty("success").GetInt32(), "both succeeded");
        AssertEqual(false, (await GetJsonAsync(host.Http, "/health")).GetProperty("busy").GetBoolean(), "busy false after job");
    }

    private static async Task TestDisabled()
    {
        using var host = TestHost.Start((instruction, context, ct) =>
            Task.FromResult(InstructionExecutionResult.Success()));

        host.Settings.Enabled = false;
        var health = await GetJsonAsync(host.Http, "/health");
        AssertEqual(false, health.GetProperty("enabled").GetBoolean(), "health enabled=false");
        var post = await SendAsync(host.Http, HttpMethod.Post, "/lock", LockJson(MakeDisc("d1")));
        AssertEqual(503, post.Status, "paused rejects job");
        AssertContains(post.Body, "paused", "paused error");
        var equipPost = await SendAsync(host.Http, HttpMethod.Post, "/equip",
            EquipJson(new[] { (MakeDisc("e1"), "Ellen") }));
        AssertEqual(503, equipPost.Status, "paused rejects equip");

        host.Settings.Enabled = true;
        var ok = await SendAsync(host.Http, HttpMethod.Post, "/lock", LockJson(MakeDisc("d1")));
        AssertEqual(202, ok.Status, "enabled again accepts");
    }

    private static async Task TestServerValidationErrors()
    {
        using var host = TestHost.Start((instruction, context, ct) =>
            Task.FromResult(InstructionExecutionResult.Success()));

        var empty = await SendAsync(host.Http, HttpMethod.Post, "/lock", "{}");
        AssertEqual(400, empty.Status, "empty lock 400");
        AssertContains(empty.Body, "at least one", "empty lock message");

        var malformed = await SendAsync(host.Http, HttpMethod.Post, "/lock", "{not json");
        AssertEqual(400, malformed.Status, "invalid JSON 400");
        AssertContains(malformed.Body, "Invalid JSON", "invalid JSON message");

        var nullBody = await SendAsync(host.Http, HttpMethod.Post, "/lock", "null");
        AssertEqual(400, nullBody.Status, "null JSON 400");
        AssertContains(nullBody.Body, "JSON object", "null JSON message");

        var noBody = await SendAsync(host.Http, HttpMethod.Post, "/lock", json: null);
        AssertEqual(400, noBody.Status, "missing body 400");

        var lockedDismantle = await SendAsync(host.Http, HttpMethod.Post, "/dismantle",
            DismantleJson(MakeDisc("d1", locked: true)));
        AssertEqual(400, lockedDismantle.Status, "locked dismantle 400");
        AssertContains(lockedDismantle.Body, "locked discs", "locked dismantle message");

        var badEquip = await SendAsync(host.Http, HttpMethod.Post, "/equip",
            EquipJson(new[] { (MakeDisc("e1"), "NoSuchAgent") }));
        AssertEqual(400, badEquip.Status, "unknown agent 400");
        AssertContains(badEquip.Body, "unknown location agent key", "unknown agent message");

        var dupIds = await SendAsync(host.Http, HttpMethod.Post, "/lock",
            LockJson(new[] { MakeDisc("same") }, new[] { MakeDisc("same") }));
        AssertEqual(400, dupIds.Status, "duplicate ids 400");
        AssertContains(dupIds.Body, "duplicate instruction id", "duplicate ids message");

        // 301 instructions rejected.
        var tooMany = Enumerable.Range(0, 301).Select(i => MakeDisc($"b{i}")).ToList();
        var tooManyReply = await SendAsync(host.Http, HttpMethod.Post, "/lock", LockJson(tooMany.ToArray()));
        AssertEqual(400, tooManyReply.Status, "301 instructions 400");
        AssertContains(tooManyReply.Body, "at most 300", "batch limit message");
    }

    private static void TestEquipUi(GameCatalogs catalogs)
    {
        AssertEqual(EquipActionButton.Remove, EquipUiText.ParseActionButton("Remove"), "Remove label");
        AssertEqual(EquipActionButton.Replace, EquipUiText.ParseActionButton("Replace"), "Replace label");
        AssertEqual(EquipActionButton.Equip, EquipUiText.ParseActionButton("Equip"), "Equip label");
        AssertEqual(EquipActionButton.Unknown, EquipUiText.ParseActionButton("Unequip All"), "Unequip All is not Equip");
        AssertEqual(EquipActionButton.Unknown, EquipUiText.ParseActionButton("Equipment"), "Equipment tab is not Equip");
        AssertEqual(EquipActionButton.Unknown, EquipUiText.ParseActionButton(""), "empty label");
        AssertTrue(EquipUiText.LooksLikeBottomTabs("Base Stats skils Equipment"), "bottom tabs OCR");
        AssertTrue(!EquipUiText.LooksLikeBottomTabs("Unequip anRemoveEnhance"), "slot list bar is not bottom tabs");
        AssertTrue(EquipUiText.LooksLikeSlotListBar("Unequip anRemoveEnhance"), "slot list bar OCR");
        AssertTrue(EquipUiText.IsOwnerSwitchPromptText("Yunkui Tales [1] is currently equipped by Yidhari. switch?"), "prompt text");
        AssertTrue(!EquipUiText.IsOwnerSwitchPromptText("ATK+16%C"), "detail text is not prompt");
        AssertTrue(EquipUiText.LooksLikeCharacterMenu("Base Skills Equipment"), "character menu OCR");
        AssertTrue(!EquipUiText.LooksLikeCharacterMenu("Base Stats Skills Equipment"), "bottom tabs are not the character menu");
        AssertTrue(EquipUiText.LooksLikeInGameScreen("Camera Tab Shortcut Wheel"), "in-game key hints OCR");
        AssertTrue(!EquipUiText.LooksLikeInGameScreen("Dismantle"), "storage button is not in-game hints");

        var captures = Path.Combine(AppPaths.FindProjectDirectory(), "calibration", "captures");
        var profile = ScanProfileFile.Load().ResolveRequired("agent-en-1920x1080");

        // Pixel probe on the prompt capture and negative controls (no OCR model needed).
        var promptCapture = Path.Combine(captures, "20261220-202434-139-owner_switch_prompt.png");
        if (File.Exists(promptCapture))
        {
            using (var bitmap = new Bitmap(promptCapture))
            {
                AssertTrue(EquipScreenProbe.IsOwnerSwitchPromptShown(bitmap, profile), "prompt capture shows Confirm icon");
            }

            foreach (var negative in new[]
            {
                "20261222-082835-584-equipment_slot_occupied.png",
                "20261222-094203-475-agent_filter_applied.png",
                "20261222-074353-928-agent_equipment_screen.png",
            })
            {
                var path = Path.Combine(captures, negative);
                if (File.Exists(path))
                {
                    using var bitmap = new Bitmap(path);
                    AssertTrue(!EquipScreenProbe.IsOwnerSwitchPromptShown(bitmap, profile), $"{negative} has no prompt Confirm icon");
                }
            }
        }

        var model = AppPaths.ModelFile;
        var dict = AppPaths.CharacterDictFile;
        if (!File.Exists(model) || !File.Exists(dict) || !File.Exists(promptCapture))
        {
            Console.WriteLine("      (skipped capture OCR: OCR model or capture missing)");
            return;
        }

        using var recognizer = new ZZZManager.Ocr.PaddleOcrRecognizer(model, dict, intraOpThreads: 1);
        string Ocr(string captureName, string rectKey)
        {
            using var bitmap = new Bitmap(Path.Combine(captures, captureName));
            return RecognizeRawRect(bitmap, profile, rectKey, recognizer);
        }

        string OcrMany(string captureName, params string[] rectKeys)
        {
            using var bitmap = new Bitmap(Path.Combine(captures, captureName));
            return string.Join(" ", rectKeys.Select(rectKey => RecognizeRawRect(bitmap, profile, rectKey, recognizer)));
        }

        var promptText = Ocr("20261220-202434-139-owner_switch_prompt.png", "ownerSwitchPrompt");
        Console.WriteLine($"      prompt text=\"{promptText}\"");
        AssertTrue(EquipUiText.IsOwnerSwitchPromptText(promptText), $"prompt OCR '{promptText}' looks like the owner-switch prompt");

        var replaceText = Ocr("20261220-202429-365-equip_replace_button.png", "equipActionButton");
        Console.WriteLine($"      replace button text=\"{replaceText}\"");
        AssertEqual(EquipActionButton.Replace, EquipUiText.ParseActionButton(replaceText), "Replace button OCR");

        var removeText = Ocr("20261222-094203-475-agent_filter_applied.png", "equipActionButton");
        Console.WriteLine($"      remove button text=\"{removeText}\"");
        AssertEqual(EquipActionButton.Remove, EquipUiText.ParseActionButton(removeText), "Remove button OCR");

        var slotBarText = Ocr("20261222-094203-475-agent_filter_applied.png", "bottomTabs");
        Console.WriteLine($"      slot list bar text=\"{slotBarText}\"");
        AssertTrue(EquipUiText.LooksLikeSlotListBar(slotBarText), $"slot list bar OCR '{slotBarText}' detected");
        AssertTrue(!EquipUiText.LooksLikeBottomTabs(slotBarText), "slot list bar is not bottom tabs");

        var tabsText = Ocr("20261222-074353-928-agent_equipment_screen.png", "bottomTabs");
        Console.WriteLine($"      bottom tabs text=\"{tabsText}\"");
        AssertTrue(EquipUiText.LooksLikeBottomTabs(tabsText), $"bottom tabs OCR '{tabsText}' detected");

        var characterMenuCapture = "20261222-153000-000-character_menu.png";
        if (File.Exists(Path.Combine(captures, characterMenuCapture)))
        {
            var menuText = OcrMany(characterMenuCapture, "characterMenuBase", "characterMenuSkills", "characterMenuEquipment");
            Console.WriteLine($"      character menu buttons text=\"{menuText}\"");
            AssertTrue(EquipUiText.LooksLikeCharacterMenu(menuText), $"character menu OCR '{menuText}' detected");
            var menuTabs = Ocr(characterMenuCapture, "bottomTabs");
            AssertTrue(!EquipUiText.LooksLikeBottomTabs(menuTabs), $"character menu tabs '{menuTabs}' are not bottom tabs");
            AssertTrue(!EquipUiText.LooksLikeSlotListBar(menuTabs), $"character menu tabs '{menuTabs}' are not a slot list bar");
            var menuButton = Ocr(characterMenuCapture, "equipActionButton");
            AssertEqual(EquipActionButton.Unknown, EquipUiText.ParseActionButton(menuButton), $"character menu action button '{menuButton}'");
            using var menuBitmap = new Bitmap(Path.Combine(captures, characterMenuCapture));
            var headerCoords = profile.Rectangles["agentNameHeader"];
            var headerRect = Rectangle.FromLTRB(headerCoords[0], headerCoords[1], headerCoords[2], headerCoords[3]);
            var menuHeader = AgentNameRecognizer.Recognize(menuBitmap, headerRect, catalogs, recognizer);
            AssertTrue(!menuHeader.Recognized, "character menu has no agent name header");
        }
        else
        {
            Console.WriteLine("      (skipped character menu capture OCR: capture missing)");
        }

        var inGameCapture = "20261222-153000-001-in_game_screen.png";
        if (File.Exists(Path.Combine(captures, inGameCapture)))
        {
            var hints = OcrMany(inGameCapture, "worldCameraHint", "worldShortcutHint");
            Console.WriteLine($"      in-game hints text=\"{hints}\"");
            AssertTrue(EquipUiText.LooksLikeInGameScreen(hints), $"in-game hints OCR '{hints}' detected");
            var notMenu = OcrMany(inGameCapture, "characterMenuBase", "characterMenuSkills", "characterMenuEquipment");
            AssertTrue(!EquipUiText.LooksLikeCharacterMenu(notMenu), $"in-game screen buttons '{notMenu}' are not the character menu");
            var notTabs = Ocr(inGameCapture, "bottomTabs");
            AssertTrue(!EquipUiText.LooksLikeBottomTabs(notTabs) && !EquipUiText.LooksLikeSlotListBar(notTabs),
                $"in-game screen tabs '{notTabs}' are not agent tabs");
            using var gameBitmap = new Bitmap(Path.Combine(captures, inGameCapture));
            var gameHeaderCoords = profile.Rectangles["agentNameHeader"];
            var gameHeaderRect = Rectangle.FromLTRB(gameHeaderCoords[0], gameHeaderCoords[1], gameHeaderCoords[2], gameHeaderCoords[3]);
            var gameHeader = AgentNameRecognizer.Recognize(gameBitmap, gameHeaderRect, catalogs, recognizer);
            AssertTrue(!gameHeader.Recognized, $"in-game screen has no agent name header ('{gameHeader.RawText}')");
        }
        else
        {
            Console.WriteLine("      (skipped in-game capture OCR: capture missing)");
        }
    }

    private static string RecognizeRawRect(Bitmap bitmap, ScanProfile profile, string rectKey, ZZZManager.Ocr.PaddleOcrRecognizer recognizer)
    {
        var coords = profile.Rectangles[rectKey];
        var rect = Rectangle.FromLTRB(coords[0], coords[1], coords[2], coords[3]);
        var pixel = FilterProbe.ScaleRect(profile, bitmap.Size, rect);
        var results = recognizer.Recognize(bitmap, new[] { pixel });
        return string.Join(" ", results.Select(r => r.Text?.Trim() ?? string.Empty).Where(t => t.Length > 0));
    }

    private sealed class FakeEquipmentSource : IEquipmentActionSource
    {
        public EquipTargetResult FindResult { get; set; } = EquipTargetResult.FoundResult();
        public int FindCalls { get; private set; }
        public string? LastFindAgent { get; private set; }
        public int LastFindSlot { get; private set; }
        public bool LastApplyFilter { get; private set; }
        public bool ThrowCancelledOnFind { get; set; }
        public EquipActionButton Button { get; set; } = EquipActionButton.Replace;
        public bool Prompt { get; set; }
        public bool PromptAfterClick { get; set; }
        public EquipActionButton? ButtonAfterClick { get; set; }
        public EquipActionButton? ButtonAfterUnequip { get; set; }
        public bool ConfirmDismissesPrompt { get; set; } = true;
        public int ButtonReads { get; private set; }
        public int Clicks { get; private set; }
        public EquipActionButton? LastClickedButton { get; private set; }
        public int Confirms { get; private set; }
        public int Clears { get; private set; }
        public bool ClearResult { get; set; } = true;

        public Task<EquipTargetResult> FindTargetAsync(string agentKey, int slotNumber, DiscDto target, bool applyFilter, CancellationToken cancellationToken)
        {
            FindCalls++;
            LastFindAgent = agentKey;
            LastFindSlot = slotNumber;
            LastApplyFilter = applyFilter;
            if (ThrowCancelledOnFind)
            {
                throw new OperationCanceledException();
            }

            return Task.FromResult(FindResult);
        }

        public Task<EquipActionButton> ReadActionButtonAsync(CancellationToken cancellationToken)
        {
            ButtonReads++;
            return Task.FromResult(Button);
        }

        public Task ClickActionButtonAsync(CancellationToken cancellationToken)
        {
            Clicks++;
            LastClickedButton = Button;
            if (Button == EquipActionButton.Remove)
            {
                if (ButtonAfterUnequip is { } afterUnequip)
                {
                    Button = afterUnequip;
                }
            }
            else if (PromptAfterClick)
            {
                Prompt = true;
            }
            else if (ButtonAfterClick is { } afterClick)
            {
                Button = afterClick;
            }

            return Task.CompletedTask;
        }

        public Task<bool> IsOwnerSwitchPromptShownAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(Prompt);
        }

        public Task ConfirmOwnerSwitchAsync(CancellationToken cancellationToken)
        {
            Confirms++;
            if (ConfirmDismissesPrompt)
            {
                Prompt = false;
                if (ButtonAfterClick is { } afterClick)
                {
                    Button = afterClick;
                }
            }

            return Task.CompletedTask;
        }

        public Task<bool> ClearFilterAsync(CancellationToken cancellationToken)
        {
            Clears++;
            return Task.FromResult(ClearResult);
        }
    }

    private sealed class StubInstructionExecutor : IInstructionExecutor
    {
        public int Calls { get; private set; }

        public Task<InstructionExecutionResult> ExecuteAsync(JobInstruction instruction, InstructionExecutionContext context, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(InstructionExecutionResult.Success("stub"));
        }
    }

    private static async Task TestEquipExecutor()
    {
        var disc = new DiscDto
        {
            Id = "eq1",
            SetKey = "woodpecker_electro",
            SlotKey = "4",
            Rarity = "S",
            Level = 15,
            MainStatKey = "crit_rate_",
            Substats = new List<DiscSubstatDto>(),
        };

        EquipmentActionExecutor MakeExecutor(FakeEquipmentSource source, bool useFilter = true)
        {
            return new EquipmentActionExecutor(source, (_, _) => Task.CompletedTask)
            {
                UseInGameFilters = useFilter,
                ButtonTimeoutMs = 50,
                InitialReadTimeoutMs = 40,
                PromptTimeoutMs = 60,
                PromptDismissTimeoutMs = 40,
                PollIntervalMs = 1,
            };
        }

        async Task<InstructionExecutionResult> Run(
            EquipmentActionExecutor executor,
            string targetLocation,
            DiscDto dto,
            bool dryRun = false)
        {
            return await executor.ExecuteAsync(
                new JobInstruction("eq1", JobAction.Equip, dto, targetLocation),
                new InstructionExecutionContext("job-eq", 0, 1, dryRun),
                CancellationToken.None).ConfigureAwait(false);
        }

        // 1. Direct Equip/Replace without an owner-switch prompt.
        var direct = new FakeEquipmentSource
        {
            Button = EquipActionButton.Replace,
            PromptAfterClick = false,
            ButtonAfterClick = EquipActionButton.Remove,
        };
        using (var executor = MakeExecutor(direct))
        {
            var result = await Run(executor, "alice", disc);
            AssertEqual(InstructionOutcome.Success, result.Outcome, "replace succeeds");
            AssertContains(result.Message ?? "", "equipped", "replace message");
            AssertEqual("alice", direct.LastFindAgent, "equip target agent");
            AssertEqual(4, direct.LastFindSlot, "equip slot");
            AssertTrue(direct.LastApplyFilter, "filter requested when enabled");
            AssertEqual(1, direct.Clicks, "replace clicked once");
            AssertEqual(EquipActionButton.Replace, direct.LastClickedButton, "clicked label recorded");
            AssertEqual(0, direct.Confirms, "no confirm without prompt");
            AssertEqual(1, direct.Clears, "filter cleared after success");
        }

        // 2. Equip with owner-switch prompt confirmed.
        var prompt = new FakeEquipmentSource
        {
            Button = EquipActionButton.Equip,
            PromptAfterClick = true,
            ButtonAfterClick = EquipActionButton.Remove,
        };
        using (var executor = MakeExecutor(prompt))
        {
            var result = await Run(executor, "alice", disc);
            AssertEqual(InstructionOutcome.Success, result.Outcome, "owner switch confirmed succeeds");
            AssertEqual(1, prompt.Confirms, "confirm clicked once");
            AssertEqual(1, prompt.Clicks, "equip clicked once");
            AssertContains(result.Message ?? "", "owner switch", "owner switch noted");
        }

        // 3. Already equipped -> Remove button -> already_correct, no click.
        var already = new FakeEquipmentSource { Button = EquipActionButton.Remove };
        using (var executor = MakeExecutor(already))
        {
            var result = await Run(executor, "alice", disc);
            AssertEqual(InstructionOutcome.AlreadyCorrect, result.Outcome, "already equipped");
            AssertEqual(0, already.Clicks, "already equipped clicks nothing");
            AssertEqual(1, already.Clears, "filter still cleared");
        }

        // 4. Dry run verifies the button label but clicks nothing and does not filter.
        var dry = new FakeEquipmentSource { Button = EquipActionButton.Replace, ButtonAfterClick = EquipActionButton.Remove };
        using (var executor = MakeExecutor(dry))
        {
            var result = await Run(executor, "alice", disc, dryRun: true);
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "dry run is verify-only");
            AssertContains(result.Message ?? "", "Dry run", "dry run prefix");
            AssertContains(result.Message ?? "", "Replace", "dry run button hint");
            AssertTrue(!dry.LastApplyFilter, "dry run does not apply filter");
            AssertEqual(0, dry.Clicks, "dry run clicks nothing");
            AssertEqual(0, dry.Clears, "dry run does not clear filter");
        }

        // 5. Unequip (empty target location) uses the disc's owner and Remove -> Equip.
        var unequipDisc = new DiscDto
        {
            Id = "eq2",
            SetKey = disc.SetKey,
            SlotKey = "4",
            Rarity = disc.Rarity,
            Level = disc.Level,
            MainStatKey = disc.MainStatKey,
            Substats = new List<DiscSubstatDto>(),
            Location = "alice",
        };
        var unequip = new FakeEquipmentSource
        {
            Button = EquipActionButton.Remove,
            ButtonAfterUnequip = EquipActionButton.Equip,
        };
        using (var executor = MakeExecutor(unequip))
        {
            var result = await Run(executor, string.Empty, unequipDisc);
            AssertEqual(InstructionOutcome.Success, result.Outcome, "unequip succeeds");
            AssertContains(result.Message ?? "", "unequipped", "unequip message");
            AssertEqual("alice", unequip.LastFindAgent, "unequip uses disc owner");
            AssertEqual(1, unequip.Clicks, "Remove clicked once");
            AssertEqual(EquipActionButton.Remove, unequip.LastClickedButton, "unequip clicked Remove");
        }

        // 6. Unequip when the disc is not equipped -> already_correct.
        var notEquipped = new FakeEquipmentSource { Button = EquipActionButton.Equip };
        using (var executor = MakeExecutor(notEquipped))
        {
            var result = await Run(executor, string.Empty, unequipDisc);
            AssertEqual(InstructionOutcome.AlreadyCorrect, result.Outcome, "unequip not equipped is already correct");
            AssertEqual(0, notEquipped.Clicks, "not equipped clicks nothing");
        }

        // 7. Unequip without an owner location fails closed.
        var noOwner = new DiscDto { Id = "eq3", SetKey = disc.SetKey, SlotKey = "4", Rarity = "S", Level = 15, MainStatKey = disc.MainStatKey, Substats = new List<DiscSubstatDto>(), Location = "" };
        var noOwnerSource = new FakeEquipmentSource();
        using (var executor = MakeExecutor(noOwnerSource))
        {
            var result = await Run(executor, string.Empty, noOwner);
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "unequip without owner is ui_error");
            AssertEqual(0, noOwnerSource.FindCalls, "unequip without owner touches nothing");
        }

        // 8. Target not found.
        var notFoundSource = new FakeEquipmentSource { FindResult = EquipTargetResult.NotFound("not in list") };
        using (var executor = MakeExecutor(notFoundSource))
        {
            var result = await Run(executor, "alice", disc);
            AssertEqual(InstructionOutcome.NotFound, result.Outcome, "not found");
            AssertEqual(0, notFoundSource.Clicks, "not found clicks nothing");
        }

        // 9. Unreadable action button -> ocr_error.
        var unreadable = new FakeEquipmentSource { Button = EquipActionButton.Unknown };
        using (var executor = MakeExecutor(unreadable))
        {
            var result = await Run(executor, "alice", disc);
            AssertEqual(InstructionOutcome.OcrError, result.Outcome, "unreadable button is ocr_error");
            AssertEqual(0, unreadable.Clicks, "unreadable button clicks nothing");
        }

        // 10. Equip click does not turn into Remove and no prompt appears -> ui_error.
        var noChange = new FakeEquipmentSource { Button = EquipActionButton.Equip, ButtonAfterClick = EquipActionButton.Equip };
        using (var executor = MakeExecutor(noChange))
        {
            var result = await Run(executor, "alice", disc);
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "unverified equip is ui_error");
            AssertContains(result.Message ?? "", "could not be verified", "unverified equip message");
            AssertEqual(3, noChange.Clicks, "equip click retried to the attempt cap before failing");
        }

        // 11. Owner-switch prompt does not close after Confirm -> ui_error.
        var stuckPrompt = new FakeEquipmentSource { Button = EquipActionButton.Equip, PromptAfterClick = true, ConfirmDismissesPrompt = false };
        using (var executor = MakeExecutor(stuckPrompt))
        {
            var result = await Run(executor, "alice", disc);
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "stuck prompt is ui_error");
            AssertContains(result.Message ?? "", "did not close", "stuck prompt message");
            AssertEqual(3, stuckPrompt.Confirms, "confirm retried to the attempt cap");
        }

        // 12. Owner-switch prompt closes but the button never becomes Remove -> ui_error.
        var noRemove = new FakeEquipmentSource { Button = EquipActionButton.Equip, PromptAfterClick = true };
        using (var executor = MakeExecutor(noRemove))
        {
            var result = await Run(executor, "alice", disc);
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "missing Remove after switch is ui_error");
            AssertContains(result.Message ?? "", "after the owner switch", "post-switch message");
            AssertEqual(1, noRemove.Confirms, "confirm clicked once");
        }

        // 13. Unequip click does not turn into Equip -> ui_error.
        var removeStuck = new FakeEquipmentSource { Button = EquipActionButton.Remove };
        using (var executor = MakeExecutor(removeStuck))
        {
            var result = await Run(executor, string.Empty, unequipDisc);
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "unverified unequip is ui_error");
            AssertContains(result.Message ?? "", "instead of Equip", "unequip verification message");
            AssertEqual(3, removeStuck.Clicks, "Remove click retried to the attempt cap before failing");
        }

        // 14. With filters disabled the executor does not request or clear the filter.
        var noFilter = new FakeEquipmentSource { Button = EquipActionButton.Replace, ButtonAfterClick = EquipActionButton.Remove };
        using (var executor = MakeExecutor(noFilter, useFilter: false))
        {
            var result = await Run(executor, "alice", disc);
            AssertEqual(InstructionOutcome.Success, result.Outcome, "no-filter equip succeeds");
            AssertTrue(!noFilter.LastApplyFilter, "filter not requested when disabled");
            AssertEqual(0, noFilter.Clears, "filter not cleared when disabled");
        }

        // 15. Cancellation propagates and still attempts filter cleanup.
        var cancelled = new FakeEquipmentSource { ThrowCancelledOnFind = true };
        using (var executor = MakeExecutor(cancelled))
        {
            var threw = false;
            try
            {
                await Run(executor, "alice", disc);
            }
            catch (OperationCanceledException)
            {
                threw = true;
            }

            AssertTrue(threw, "cancellation propagates");
            AssertEqual(1, cancelled.Clears, "filter cleanup attempted on cancellation");
            AssertEqual(0, cancelled.Clicks, "cancellation clicks nothing");
        }

        // 16. Composite executor routes Equip to the equip executor and other actions to warehouse.
        var warehouseStub = new StubInstructionExecutor();
        var equipmentStub = new StubInstructionExecutor();
        var composite = new ManagerInstructionExecutor(warehouseStub, equipmentStub);
        await composite.ExecuteAsync(
            new JobInstruction("c1", JobAction.Equip, disc, "alice"),
            new InstructionExecutionContext("job-c", 0, 1, false),
            CancellationToken.None).ConfigureAwait(false);
        AssertEqual(1, equipmentStub.Calls, "Equip routed to the equipment executor");
        AssertEqual(0, warehouseStub.Calls, "Equip not routed to the warehouse executor");
        await composite.ExecuteAsync(
            new JobInstruction("c2", JobAction.Lock, disc, string.Empty),
            new InstructionExecutionContext("job-c", 0, 1, false),
            CancellationToken.None).ConfigureAwait(false);
        AssertEqual(1, warehouseStub.Calls, "Lock routed to the warehouse executor");
        AssertEqual(1, equipmentStub.Calls, "Lock not routed to the equipment executor");
    }

    private static async Task TestEquipAndDismantle()
    {
        var instructions = new List<JobInstruction>();
        using var host = TestHost.Start((instruction, context, ct) =>
        {
            lock (instructions)
            {
                instructions.Add(instruction);
            }

            return Task.FromResult(InstructionExecutionResult.Success());
        });

        var equipPost = await SendAsync(host.Http, HttpMethod.Post, "/equip",
            EquipJson(new[] { (MakeDisc("e1"), "ZhuYuan"), (MakeDisc("e2"), "") }));
        AssertEqual(202, equipPost.Status, $"equip accepted ({equipPost.Body})");
        using var accepted = JsonDocument.Parse(equipPost.Body);
        var equipJob = accepted.RootElement.GetProperty("jobId").GetString()!;
        await WaitForCompletedAsync(host.Http, equipJob);
        AssertEqual(2, instructions.Count, "equip instruction count");
        AssertEqual(JobAction.Equip, instructions[0].Action, "equip action");
        AssertEqual("ZhuYuan", instructions[0].TargetLocation, "equip target");
        AssertEqual("", instructions[1].TargetLocation, "unequip target");
        AssertEqual("WoodpeckerElectro", instructions[0].Disc.SetKey, "equip disc passed through");

        var dismantlePost = await SendAsync(host.Http, HttpMethod.Post, "/dismantle",
            DismantleJson(MakeDisc("d1"), MakeDisc("d2")));
        AssertEqual(202, dismantlePost.Status, $"dismantle accepted ({dismantlePost.Body})");
        using var dismantleAccepted = JsonDocument.Parse(dismantlePost.Body);
        await WaitForCompletedAsync(host.Http, dismantleAccepted.RootElement.GetProperty("jobId").GetString()!);
        AssertEqual(4, instructions.Count, "total instruction count");
        AssertEqual(JobAction.Dismantle, instructions[2].Action, "dismantle action");

        // Optional unmark list is accepted.
        var unmarkJson = JsonSerializer.Serialize(new DismantleRequest
        {
            Dismantle = new() { MakeDisc("u1") },
            Unmark = new() { MakeDisc("u2") },
        });
        var unmarkPost = await SendAsync(host.Http, HttpMethod.Post, "/dismantle", unmarkJson);
        AssertEqual(202, unmarkPost.Status, $"unmark accepted ({unmarkPost.Body})");
        using var unmarkAccepted = JsonDocument.Parse(unmarkPost.Body);
        AssertEqual(2, unmarkAccepted.RootElement.GetProperty("total").GetInt32(), "unmark total");
        await WaitForCompletedAsync(host.Http, unmarkAccepted.RootElement.GetProperty("jobId").GetString()!);
        AssertEqual(JobAction.Unmark, instructions[5].Action, "unmark action");
    }

    private static async Task TestDryRun()
    {
        var dryRuns = new List<bool>();
        using var host = TestHost.Start(
            (instruction, context, ct) =>
            {
                dryRuns.Add(context.DryRun);
                return Task.FromResult(InstructionExecutionResult.Success());
            },
            configure: settings => settings.DryRun = true);

        var post = await SendAsync(host.Http, HttpMethod.Post, "/lock", LockJson(MakeDisc("d1")));
        AssertEqual(202, post.Status, "dry-run accepted");
        using var accepted = JsonDocument.Parse(post.Body);
        await WaitForCompletedAsync(host.Http, accepted.RootElement.GetProperty("jobId").GetString()!);
        AssertEqual(1, dryRuns.Count, "executor called");
        AssertEqual(true, dryRuns[0], "dry-run flag reached executor");
    }

    private static async Task TestCancellation()
    {
        using var host = TestHost.Start(async (instruction, context, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return InstructionExecutionResult.Success();
        });

        var post = await SendAsync(host.Http, HttpMethod.Post, "/lock",
            LockJson(MakeDisc("c1"), MakeDisc("c2"), MakeDisc("c3")));
        AssertEqual(202, post.Status, "cancel job accepted");
        using var accepted = JsonDocument.Parse(post.Body);
        var jobId = accepted.RootElement.GetProperty("jobId").GetString()!;
        await WaitForRunningAsync(host.Http);

        AssertTrue(host.Engine.CancelCurrent(), "cancel returns true while running");
        AssertTrue(!host.Engine.CancelCurrent() || host.Engine.IsBusy, "second cancel tolerated");

        var completed = await WaitForCompletedAsync(host.Http, jobId);
        var summary = completed.GetProperty("summary");
        AssertEqual(3, summary.GetProperty("total").GetInt32(), "cancelled total");
        AssertEqual(3, summary.GetProperty("aborted").GetInt32(), "cancelled aborted");
        AssertEqual("cancelled", summary.GetProperty("note").GetString(), "cancelled note");

        var result = await GetJsonAsync(host.Http, $"/result?jobId={jobId}");
        var results = result.GetProperty("results");
        AssertEqual(3, results.GetArrayLength(), "cancelled results count");
        for (var i = 0; i < 3; i++)
        {
            AssertEqual("aborted", results[i].GetProperty("status").GetString(), $"result[{i}] aborted");
        }

        AssertTrue(!host.Engine.CancelCurrent(), "cancel without active job returns false");
    }

    private static async Task TestServerMisc()
    {
        using var host = TestHost.Start((instruction, context, ct) =>
            Task.FromResult(InstructionExecutionResult.Success()));

        AssertEqual(404, (await SendAsync(host.Http, HttpMethod.Get, "/nope")).Status, "unknown GET 404");
        AssertEqual(404, (await SendAsync(host.Http, HttpMethod.Post, "/nope", "{}")).Status, "unknown POST 404");
        AssertEqual(405, (await SendAsync(host.Http, HttpMethod.Post, "/status", "{}")).Status, "POST /status 405");
        AssertEqual(405, (await SendAsync(host.Http, HttpMethod.Get, "/lock")).Status, "GET /lock 405");
        AssertEqual(405, (await SendAsync(host.Http, HttpMethod.Put, "/health")).Status, "PUT /health 405");

        // URL-encoded jobId query is decoded (unknown id -> 404, not 400).
        var encoded = await SendAsync(host.Http, HttpMethod.Get, "/result?jobId=abc%2Ddef");
        AssertEqual(404, encoded.Status, "encoded unknown job 404");

        // Oversized Content-Length -> 413 before reading the body.
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, host.Server.Port);
        await using var stream = tcp.GetStream();
        var raw = "POST /lock HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: application/json\r\n" +
            $"Content-Length: {JobLimits.MaxBodyBytes + 1}\r\nOrigin: http://localhost:3000\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(raw));
        using var reader = new StreamReader(stream, Encoding.ASCII);
        var statusLine = await reader.ReadLineAsync();
        AssertTrue(statusLine is not null && statusLine.Contains(" 413 ", StringComparison.Ordinal),
            $"expected 413, got '{statusLine}'");

        // gameAlive throwing must not break /health.
        using var host2 = TestHost.Start(
            (instruction, context, ct) => Task.FromResult(InstructionExecutionResult.Success()),
            gameAlive: () => throw new InvalidOperationException("probe failed"));
        var health = await GetJsonAsync(host2.Http, "/health");
        AssertEqual(false, health.GetProperty("gameAlive").GetBoolean(), "gameAlive false on probe failure");

        // Capability probe results are exposed as-is; dry-run mode is reported in capabilities.
        using var host3 = TestHost.Start(
            (instruction, context, ct) => Task.FromResult(InstructionExecutionResult.Success()),
            gameAlive: () => true,
            configure: settings => settings.DryRun = true,
            capabilityProbe: alive => new HealthCapabilities
            {
                OcrReady = true,
                Tune = new ActionCapabilityHealth { Supported = true, Ready = true },
                Upgrade = new ActionCapabilityHealth { Supported = true, Ready = false, Reason = "OCR model is not ready: test" },
            });
        var capHealth = await GetJsonAsync(host3.Http, "/health");
        var cap3 = capHealth.GetProperty("capabilities");
        AssertEqual(true, cap3.GetProperty("dryRun").GetBoolean(), "dry-run mode in capabilities");
        AssertEqual(true, cap3.GetProperty("tune").GetProperty("ready").GetBoolean(), "injected tune ready");
        AssertEqual(false, cap3.GetProperty("upgrade").GetProperty("ready").GetBoolean(), "injected upgrade not ready");
        AssertEqual("OCR model is not ready: test", cap3.GetProperty("upgrade").GetProperty("reason").GetString(), "injected upgrade reason");

        // Default probe: with no game window every action is supported but not ready, with a reason.
        var evaluated = CapabilityProbe.Evaluate(gameAlive: false, dryRun: false);
        AssertEqual(true, evaluated.Tune.Supported, "default probe tune supported");
        AssertEqual(true, evaluated.Upgrade.Supported, "default probe upgrade supported");
        AssertEqual(false, evaluated.Tune.Ready, "default probe tune not ready without game");
        AssertEqual(false, evaluated.Upgrade.Ready, "default probe upgrade not ready without game");
        AssertTrue(!string.IsNullOrWhiteSpace(evaluated.Tune.Reason), "default probe tune reason");
        AssertTrue(!string.IsNullOrWhiteSpace(evaluated.Upgrade.Reason), "default probe upgrade reason");
    }

    private static void TestTuneUi(GameCatalogs catalogs)
    {
        AssertEqual(TrackDialogButton.Replace, TuneUiText.ParseTrackDialogButton("Replace"), "track Replace");
        AssertEqual(TrackDialogButton.Cancel, TuneUiText.ParseTrackDialogButton("Cancel"), "track Cancel");
        AssertEqual(TrackDialogButton.Unknown, TuneUiText.ParseTrackDialogButton("Tune x01"), "track unknown");
        AssertTrue(TuneUiText.LooksLikeTrackSettings("Track Settings"), "track settings title");
        AssertTrue(TuneUiText.LooksLikeStatsSelection("Stats Selection"), "stats selection title");
        AssertTrue(TuneUiText.LooksLikeCustomizationMain("Press the number to select a Drive Disc partition"), "custom main title");
        AssertTrue(TuneUiText.LooksLikeCustomizationMain("Guaranteed S-Rank Drive Disc for a random partition"), "custom main description");
        AssertTrue(!TuneUiText.LooksLikeCustomizationMain("Base Skills Equipment"), "character menu is not custom main");
        AssertTrue(TuneUiText.LooksLikeMainStatConfirm("Main Stat Oriented: CRIT Rate"), "main stat confirm title");
        AssertTrue(TuneUiText.LooksLikeMainStatConfirm("Consume the above materials to obtain Bunny in Wonderland [4] x1?"), "main stat confirm materials");
        AssertTrue(!TuneUiText.LooksLikeMainStatConfirm("Stats Selection"), "stats selection is not confirm prompt");
        AssertTrue(TuneUiText.LooksLikeTuningResults("Tuning Results:"), "results title");
        AssertTrue(TuneUiText.LooksLikeReturnButton("Return"), "return button text");
        AssertTrue(TuneUiText.LooksLikeReturnButton("Retum"), "return button OCR slip");
        AssertTrue(!TuneUiText.LooksLikeReturnButton("6 Partitlong x01"), "repeat button is not return");
        AssertTrue(TuneUiText.LooksLikeRepeatButton("6 Partitlong x01"), "repeat button text");
        AssertTrue(!TuneUiText.LooksLikeRepeatButton("Return"), "return is not repeat");
        AssertTrue(!TuneUiText.LooksLikeTuningResults("Tune Partition 4 x 01"), "tune button is not results");
        AssertTrue(TuneUiText.LooksLikeSkip("Skip"), "skip label");
        AssertTrue(TuneUiText.IsRandomPartition("Guaranteed S-Rank Drive Disc for a random partition"), "random description");
        AssertTrue(!TuneUiText.IsRandomPartition("Guaranteed S-Rank Drive Disc for a selected partition"), "selected description");
        AssertTrue(TuneUiText.LooksLikePartitionDescription("Guaranteed S-Rank Drive Disc for a random partition"), "partition description");
        AssertEqual(0, TuneUiText.ParseSubstatCount("0/2"), "substat count 0");
        AssertEqual<int?>(2, TuneUiText.ParseSubstatCount("2 / 2"), "substat count 2");
        AssertEqual<int?>(null, TuneUiText.ParseSubstatCount("nope"), "substat count unreadable");
        AssertEqual<long?>(144, TuneUiText.ParseNumber("000144"), "parse balance with leading zeros");
        AssertEqual<long?>(30, TuneUiText.ParseNumber(" 30 "), "parse cost");
        AssertEqual<long?>(0, TuneUiText.ParseNumber("00000000"), "parse zero balance");
        AssertEqual<long?>(null, TuneUiText.ParseNumber("U"), "letters are not a number");
        AssertEqual<long?>(null, TuneUiText.ParseNumber("C3.0"), "noise is not a number");
        AssertEqual<long?>(null, TuneUiText.ParseNumber(""), "empty is not a number");

        AssertEqual("Percent ATK", TuneUiText.StatDisplayLabel(catalogs, "atk_"), "percent atk label");
        AssertEqual("CRIT Rate", TuneUiText.StatDisplayLabel(catalogs, "crit_"), "crit rate label");
        AssertEqual("atk_", TuneUiText.MatchStatKey(catalogs, "Percent ATK"), "match Percent ATK");
        AssertEqual("atk", TuneUiText.MatchStatKey(catalogs, "ATK"), "match ATK");
        AssertEqual("hp_", TuneUiText.MatchStatKey(catalogs, "Percent HP"), "match Percent HP");
        AssertEqual("hp", TuneUiText.MatchStatKey(catalogs, "HP"), "match HP");
        AssertEqual("def_", TuneUiText.MatchStatKey(catalogs, "Percent DEF"), "match Percent DEF");
        AssertEqual("def", TuneUiText.MatchStatKey(catalogs, "DEF"), "match DEF");
        AssertEqual("crit_", TuneUiText.MatchStatKey(catalogs, "CRIT Rate"), "match CRIT Rate");
        AssertEqual("crit_dmg_", TuneUiText.MatchStatKey(catalogs, "CRIT DMG"), "match CRIT DMG");
        AssertEqual("pen_", TuneUiText.MatchStatKey(catalogs, "PEN Ratio"), "match PEN Ratio");
        AssertEqual("pen", TuneUiText.MatchStatKey(catalogs, "PEN"), "match PEN");
        AssertEqual("anomProf", TuneUiText.MatchStatKey(catalogs, "Anomaly Proficiency"), "match Anomaly Proficiency");
        AssertEqual("anomMas_", TuneUiText.MatchStatKey(catalogs, "Anomaly Mastery"), "match Anomaly Mastery");
        AssertEqual("impact_", TuneUiText.MatchStatKey(catalogs, "Impact"), "match Impact");
        AssertEqual("enerRegen_", TuneUiText.MatchStatKey(catalogs, "Energy Regen"), "match Energy Regen");
        AssertEqual("physical_dmg_", TuneUiText.MatchStatKey(catalogs, "Physical DMG Bonus"), "match Physical DMG Bonus");
        AssertEqual("electric_dmg_", TuneUiText.MatchStatKey(catalogs, "Electric DMG Bonus"), "match Electric DMG Bonus");
        AssertEqual<string?>(null, TuneUiText.MatchStatKey(catalogs, "nonsense"), "unknown stat text");

        var profile = ScanProfileFile.Load().ResolveRequired("agent-en-1920x1080");
        AssertTrue(profile.Tune is not null, "agent profile has tune layout");
        var tune = profile.Tune!;
        AssertEqual(6, tune.SlotPoints.Count, "tune slot points");
        AssertEqual(4, tune.CurrencyBalanceRect.Length, "tune currency balance rect");
        AssertEqual(4, tune.TuneCost01Rect.Length, "tune cost x01 rect");
        AssertEqual(4, tune.TuneCost10Rect.Length, "tune cost x10 rect");
        AssertEqual(4, tune.TrackDialog.Columns, "track dialog columns");
        AssertEqual(2, tune.Stats.MainColumns, "stats main columns");
        AssertEqual(5, tune.Stats.MainRows, "stats main rows");
        AssertEqual(2, tune.Stats.SubColumns, "stats sub columns");
        AssertEqual(5, tune.Stats.SubRows, "stats sub rows");
        AssertTrue(tune.Confirm.Title.Length >= 4, "tune confirm title rect");
        AssertTrue(tune.Confirm.ConfirmButtonRect.Length >= 4, "tune confirm button rect");
        AssertTrue(tune.Confirm.CancelButtonRect.Length >= 4, "tune confirm cancel rect");
        AssertTrue(tune.Results.ReturnCenteredButtonRect.Length >= 4, "tune centered return rect");
    }

    private static void TestTuneCaptureOcr(GameCatalogs catalogs)
    {
        var captures = Path.Combine(AppPaths.FindProjectDirectory(), "calibration", "captures");
        var profile = ScanProfileFile.Load().ResolveRequired("agent-en-1920x1080");
        var tune = profile.Tune!;
        var model = AppPaths.ModelFile;
        var dict = AppPaths.CharacterDictFile;
        var mainCapture = Path.Combine(captures, "20261222-190000-000-customization_main.png");
        var statsCapture = Path.Combine(captures, "20261222-190000-001-stats_selection.png");
        var trackCapture = Path.Combine(captures, "20261222-190000-004-track_settings_cancel.png");
        var trackReplaceCapture = Path.Combine(captures, "20261222-190000-005-track_settings_replace.png");
        var resultsCapture = Path.Combine(captures, "20261222-190000-007-tuning_results.png");
        var skipCapture = Path.Combine(captures, "20261222-190000-006-tuning_skip.png");
        if (!File.Exists(model) || !File.Exists(dict) || !File.Exists(mainCapture) || !File.Exists(statsCapture)
            || !File.Exists(trackCapture) || !File.Exists(resultsCapture))
        {
            Console.WriteLine("      (skipped tune capture OCR: OCR model or captures missing)");
            return;
        }

        using var recognizer = new ZZZManager.Ocr.PaddleOcrRecognizer(model, dict, intraOpThreads: 1);
        string Ocr(Bitmap bitmap, int[] rect) => RecognizeStandardRect(bitmap, profile, rect, recognizer);
        string OcrSetName(Bitmap bitmap, int[] rect)
        {
            var standard = Rectangle.FromLTRB(rect[0], rect[1], rect[2], rect[3]);
            var brightLines = FilterProbe.FindBrightTextLineBands(bitmap, profile, standard, 170);
            var lines = brightLines.Count > 0 ? brightLines : FilterProbe.FindTextLineBands(bitmap, profile, standard);
            IReadOnlyList<Rectangle> regions = lines.Count > 0 ? lines : new[] { standard };
            var pixelRects = regions.Select(r => FilterProbe.ScaleRect(profile, bitmap.Size, r)).ToArray();
            var results = recognizer.Recognize(bitmap, pixelRects);
            return string.Join(" ", results.Select(r => r.Text?.Trim() ?? string.Empty).Where(t => t.Length > 0));
        }
        string OcrGreyLines(Bitmap bitmap, int[] rect)
        {
            var standard = Rectangle.FromLTRB(rect[0], rect[1], rect[2], rect[3]);
            var lines = FilterProbe.FindTextLineBands(bitmap, profile, standard);
            IReadOnlyList<Rectangle> regions = lines.Count > 0 ? lines : new[] { standard };
            var pixelRects = regions.Select(r => FilterProbe.ScaleRect(profile, bitmap.Size, r)).ToArray();
            var results = recognizer.Recognize(bitmap, pixelRects);
            return string.Join(" ", results.Select(r => r.Text?.Trim() ?? string.Empty).Where(t => t.Length > 0));
        }

        using (var main = new Bitmap(mainCapture))
        {
            var title = OcrSetName(main, tune.MainTitle);
            Console.WriteLine($"      tune main title=\"{title}\"");
            AssertTrue(TuneUiText.LooksLikeCustomizationMain(title), $"main title OCR '{title}'");
            var desc = OcrGreyLines(main, tune.PartitionDescription);
            Console.WriteLine($"      tune partition description=\"{desc}\"");
            AssertTrue(TuneUiText.LooksLikePartitionDescription(desc), $"partition description OCR '{desc}'");
            AssertTrue(TuneUiText.IsRandomPartition(desc), $"partition description OCR '{desc}' shows random");
            var setName = OcrSetName(main, tune.SetName);
            Console.WriteLine($"      tune main set name=\"{setName}\" -> {DriveDiscFilterMatcher.MatchSetName(catalogs, setName)}");
            AssertEqual("BunnyInWonderland", DriveDiscFilterMatcher.MatchSetName(catalogs, setName), "main set name OCR");
            var orientation = Ocr(main, tune.OrientationButton);
            Console.WriteLine($"      tune orientation button=\"{orientation}\"");
            var orientationLower = orientation.ToLowerInvariant();
            AssertTrue(orientationLower.Contains("orient") || orientationLower.Contains("orent"), $"orientation button OCR '{orientation}'");
            var track = Ocr(main, tune.TrackSettingsButton);
            Console.WriteLine($"      tune track settings button=\"{track}\"");
            AssertContains(track.ToLowerInvariant(), "track", "track settings button OCR");
            var tune01 = Ocr(main, tune.TuneButton01);
            var tune10 = Ocr(main, tune.TuneButton10);
            Console.WriteLine($"      tune x01=\"{tune01}\" x10=\"{tune10}\"");
            AssertContains(tune01.Replace(" ", "").ToLowerInvariant(), "01", "tune x01 OCR");
            AssertContains(tune10.Replace(" ", "").ToLowerInvariant(), "10", "tune x10 OCR");
        }

        using (var stats = new Bitmap(statsCapture))
        {
            var title = Ocr(stats, tune.Stats.Title);
            Console.WriteLine($"      stats title=\"{title}\"");
            AssertTrue(TuneUiText.LooksLikeStatsSelection(title), $"stats title OCR '{title}'");
            var currentSet = OcrSetName(stats, tune.Stats.CurrentSet);
            Console.WriteLine($"      stats current set=\"{currentSet}\" -> {DriveDiscFilterMatcher.MatchSetName(catalogs, currentSet)}");
            AssertEqual("BunnyInWonderland", DriveDiscFilterMatcher.MatchSetName(catalogs, currentSet), "stats current set OCR");
            var count = Ocr(stats, tune.Stats.SubstatCountRect);
            Console.WriteLine($"      stats substat count=\"{count}\"");
            AssertEqual<int?>(0, TuneUiText.ParseSubstatCount(count), "stats substat count OCR");

            var mainCells = BuildGridRects(
                tune.Stats.MainFirstCellCenter, tune.Stats.MainColumns, tune.Stats.MainRows,
                tune.Stats.MainCellWidth, tune.Stats.MainCellHeight, tune.Stats.MainColumnPitch, tune.Stats.MainRowPitch);
            var mainTexts = OcrCells(stats, mainCells, profile, catalogs, recognizer);
            Console.WriteLine($"      stats main OCR={string.Join(" | ", mainTexts)}");
            AssertEqual("atk_", TuneUiText.MatchStatKey(catalogs, mainTexts[0]), $"main cell 0 '{mainTexts[0]}'");
            AssertEqual("hp_", TuneUiText.MatchStatKey(catalogs, mainTexts[1]), $"main cell 1 '{mainTexts[1]}'");
            AssertEqual("def_", TuneUiText.MatchStatKey(catalogs, mainTexts[2]), $"main cell 2 '{mainTexts[2]}'");
            AssertEqual("crit_", TuneUiText.MatchStatKey(catalogs, mainTexts[3]), $"main cell 3 '{mainTexts[3]}'");
            AssertEqual("crit_dmg_", TuneUiText.MatchStatKey(catalogs, mainTexts[4]), $"main cell 4 '{mainTexts[4]}'");
            AssertEqual("anomProf", TuneUiText.MatchStatKey(catalogs, mainTexts[5]), $"main cell 5 '{mainTexts[5]}'");
            AssertTrue(BlueFraction(stats, profile, mainCells[0]) >= 0.3, "main cell 0 selected highlight");
            AssertTrue(BlueFraction(stats, profile, mainCells[2]) < 0.3, "main cell 2 not highlighted");

            var subCells = BuildGridRects(
                tune.Stats.SubFirstCellCenter, tune.Stats.SubColumns, tune.Stats.SubRows,
                tune.Stats.SubCellWidth, tune.Stats.SubCellHeight, tune.Stats.SubColumnPitch, tune.Stats.SubRowPitch);
            var subTexts = OcrCells(stats, subCells, profile, catalogs, recognizer);
            Console.WriteLine($"      stats sub OCR={string.Join(" | ", subTexts)}");
            var expectedSubs = new[] { "hp", "hp_", "atk", "atk_", "def", "def_", "pen", "crit_", "crit_dmg_", "anomProf" };
            for (var i = 0; i < expectedSubs.Length; i++)
            {
                AssertEqual(expectedSubs[i], TuneUiText.MatchStatKey(catalogs, subTexts[i]), $"sub cell {i} '{subTexts[i]}'");
            }

            var confirm = Ocr(stats, tune.Stats.ConfirmRect);
            Console.WriteLine($"      stats confirm button=\"{confirm}\"");
            AssertContains(confirm.ToLowerInvariant(), "confirm", "stats confirm button OCR");
        }

        using (var track = new Bitmap(trackCapture))
        {
            var title = Ocr(track, tune.TrackDialog.Title);
            Console.WriteLine($"      track title=\"{title}\"");
            AssertTrue(TuneUiText.LooksLikeTrackSettings(title), $"track title OCR '{title}'");
            var keys = ReadTrackTileKeys(track, profile, tune.TrackDialog, catalogs, recognizer);
            Console.WriteLine($"      track tiles={string.Join(",", keys.Select(k => k ?? "?"))}");
            foreach (var expected in new[] { "BunnyInWonderland", "YunkuiTales", "BloodwingNocturne", "MonumentOfTheStar", "ThornedRose", "FeatheredFate" })
            {
                AssertTrue(keys.Contains(expected), $"track tile {expected} OCR'd");
            }

            var cancel = Ocr(track, tune.TrackDialog.ConfirmRect);
            Console.WriteLine($"      track button cancel capture=\"{cancel}\"");
            AssertEqual(TrackDialogButton.Cancel, TuneUiText.ParseTrackDialogButton(cancel), "track Cancel OCR");
        }

        if (File.Exists(trackReplaceCapture))
        {
            using var replace = new Bitmap(trackReplaceCapture);
            var replaceText = Ocr(replace, tune.TrackDialog.ConfirmRect);
            Console.WriteLine($"      track button replace capture=\"{replaceText}\"");
            AssertEqual(TrackDialogButton.Replace, TuneUiText.ParseTrackDialogButton(replaceText), "track Replace OCR");
        }

        using (var results = new Bitmap(resultsCapture))
        {
            var title = Ocr(results, tune.Results.Title);
            Console.WriteLine($"      results title=\"{title}\"");
            AssertTrue(TuneUiText.LooksLikeTuningResults(title), $"results title OCR '{title}'");
            var returnText = Ocr(results, tune.Results.ReturnButtonRect);
            var repeatText = Ocr(results, tune.Results.RepeatButtonRect);
            Console.WriteLine($"      results return=\"{returnText}\" repeat=\"{repeatText}\"");
            AssertContains(returnText.ToLowerInvariant(), "return", "results return OCR");
            AssertContains(repeatText.ToLowerInvariant().Replace(" ", ""), "01", "results repeat OCR");
        }

        if (File.Exists(skipCapture))
        {
            using var skip = new Bitmap(skipCapture);
            var skipText = Ocr(skip, tune.Results.SkipRect);
            Console.WriteLine($"      skip button=\"{skipText}\"");
            AssertTrue(TuneUiText.LooksLikeSkip(skipText), $"skip button OCR '{skipText}'");
        }

        // Newer 1920x1080 captures from the live game: random main screen and partition 4 selected.
        var randomCapture = Path.Combine(captures, "20261223-000000-000-customization_main_random.png");
        var selectedCapture = Path.Combine(captures, "20261223-000000-001-customization_main_slot4_selected.png");
        if (File.Exists(randomCapture))
        {
            using var randomMain = new Bitmap(randomCapture);
            var randomDesc = OcrGreyLines(randomMain, tune.PartitionDescription);
            Console.WriteLine($"      new main random description=\"{randomDesc}\"");
            AssertTrue(TuneUiText.IsRandomPartition(randomDesc), $"new main random description OCR '{randomDesc}'");
            var orientation = Ocr(randomMain, tune.OrientationButton);
            Console.WriteLine($"      new orientation button=\"{orientation}\"");
            var orientationLower = orientation.ToLowerInvariant();
            AssertTrue(orientationLower.Contains("orient") || orientationLower.Contains("orent"), $"new orientation button OCR '{orientation}'");
        }

        if (File.Exists(selectedCapture))
        {
            using var selectedMain = new Bitmap(selectedCapture);
            var selectedDesc = OcrGreyLines(selectedMain, tune.PartitionDescription);
            Console.WriteLine($"      new main slot 4 description=\"{selectedDesc}\"");
            AssertTrue(TuneUiText.LooksLikePartitionDescription(selectedDesc), $"new main slot 4 description OCR '{selectedDesc}'");
            AssertTrue(!TuneUiText.IsRandomPartition(selectedDesc), $"new main slot 4 description OCR '{selectedDesc}' is not random");
        }

        var centeredResultsCapture = Path.Combine(captures, "20261223-000002-000-tuning_results_centered.png");
        if (File.Exists(centeredResultsCapture))
        {
            using var centered = new Bitmap(centeredResultsCapture);
            var title = Ocr(centered, tune.Results.Title);
            Console.WriteLine($"      centered results title=\"{title}\"");
            AssertTrue(TuneUiText.LooksLikeTuningResults(title), $"centered results title OCR '{title}'");
            var rightText = Ocr(centered, tune.Results.ReturnButtonRect);
            Console.WriteLine($"      centered results right-return rect text=\"{rightText}\"");
            AssertTrue(!TuneUiText.LooksLikeReturnButton(rightText), $"right return rect misses on centered layout '{rightText}'");
            var centeredText = Ocr(centered, tune.Results.ReturnCenteredButtonRect);
            Console.WriteLine($"      centered results return=\"{centeredText}\"");
            AssertTrue(TuneUiText.LooksLikeReturnButton(centeredText), $"centered results return OCR '{centeredText}'");
        }

        var confirmCapture = Path.Combine(captures, "20261223-000001-000-tune_confirm_mainstat.png");
        if (File.Exists(confirmCapture))
        {
            using var confirm = new Bitmap(confirmCapture);
            var confirmTitle = Ocr(confirm, tune.Confirm.Title);
            Console.WriteLine($"      tune confirm title=\"{confirmTitle}\"");
            AssertTrue(TuneUiText.LooksLikeMainStatConfirm(confirmTitle), $"tune confirm title OCR '{confirmTitle}'");
            var confirmButton = Ocr(confirm, tune.Confirm.ConfirmButtonRect);
            Console.WriteLine($"      tune confirm button=\"{confirmButton}\"");
            AssertContains(confirmButton.ToLowerInvariant(), "confirm", "tune confirm button OCR");
            var cancelButton = Ocr(confirm, tune.Confirm.CancelButtonRect);
            Console.WriteLine($"      tune confirm cancel=\"{cancelButton}\"");
            AssertContains(cancelButton.ToLowerInvariant(), "cancel", "tune confirm cancel OCR");
        }
    }

    private static List<int[]> BuildGridRects(int[] firstCenter, int columns, int rows, int cellWidth, int cellHeight, int columnPitch, int rowPitch)
    {
        var cells = new List<int[]>();
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var cx = firstCenter[0] + (column * columnPitch);
                var cy = firstCenter[1] + (row * rowPitch);
                cells.Add([cx - (cellWidth / 2), cy - (cellHeight / 2), cx + (cellWidth / 2), cy + (cellHeight / 2)]);
            }
        }

        return cells;
    }

    private static string RecognizeStandardRect(Bitmap bitmap, ScanProfile profile, int[] rect, ZZZManager.Ocr.PaddleOcrRecognizer recognizer)
    {
        var standard = Rectangle.FromLTRB(rect[0], rect[1], rect[2], rect[3]);
        var pixel = FilterProbe.ScaleRect(profile, bitmap.Size, standard);
        var results = recognizer.Recognize(bitmap, new[] { pixel });
        return string.Join(" ", results.Select(r => r.Text?.Trim() ?? string.Empty).Where(t => t.Length > 0));
    }

    private static List<string> OcrCells(
        Bitmap bitmap,
        IReadOnlyList<int[]> cells,
        ScanProfile profile,
        GameCatalogs catalogs,
        ZZZManager.Ocr.PaddleOcrRecognizer recognizer)
    {
        var pixelRects = cells.Select(rect => FilterProbe.ScaleRect(profile, bitmap.Size, Rectangle.FromLTRB(rect[0], rect[1], rect[2], rect[3]))).ToArray();
        var initial = recognizer.Recognize(bitmap, pixelRects).Select(result => result.Text?.Trim() ?? string.Empty).ToList();
        for (var i = 0; i < cells.Count; i++)
        {
            if (TuneUiText.MatchStatKey(catalogs, initial[i]) is null)
            {
                var standard = Rectangle.FromLTRB(cells[i][0], cells[i][1], cells[i][2], cells[i][3]);
                var lines = FilterProbe.FindBrightTextLineBands(bitmap, profile, standard, 170);
                if (lines.Count > 1)
                {
                    var lineRects = lines.Select(r => FilterProbe.ScaleRect(profile, bitmap.Size, r)).ToArray();
                    var joined = string.Join(" ", recognizer.Recognize(bitmap, lineRects).Select(r => r.Text?.Trim() ?? string.Empty).Where(t => t.Length > 0));
                    if (joined.Length > 0)
                    {
                        initial[i] = joined;
                    }
                }
            }
        }

        return initial;
    }

    private static double BlueFraction(Bitmap frame, ScanProfile profile, int[] rect)
    {
        var scaled = FilterProbe.ScaleRect(profile, frame.Size, Rectangle.FromLTRB(rect[0], rect[1], rect[2], rect[3]));
        var bounds = Rectangle.Intersect(scaled, new Rectangle(Point.Empty, frame.Size));
        var matched = 0;
        var total = 0;
        for (var y = bounds.Top; y < bounds.Bottom; y++)
        {
            for (var x = bounds.Left; x < bounds.Right; x++)
            {
                var pixel = frame.GetPixel(x, y);
                total++;
                if (pixel.B >= 120 && pixel.B - pixel.R >= 30 && pixel.B - pixel.G >= 10 && pixel.R < 180)
                {
                    matched++;
                }
            }
        }

        return total == 0 ? 0 : matched / (double)total;
    }

    private static List<string?> ReadTrackTileKeys(
        Bitmap bitmap,
        ScanProfile profile,
        TuneTrackDialogLayout dialog,
        GameCatalogs catalogs,
        ZZZManager.Ocr.PaddleOcrRecognizer recognizer)
    {
        var keys = new List<string?>();
        for (var row = 0; row < dialog.VisibleRows; row++)
        {
            for (var column = 0; column < dialog.Columns; column++)
            {
                var topLeftX = dialog.FirstCellCenter[0] - (dialog.CellWidth / 2) + (column * dialog.ColumnPitch);
                var topLeftY = dialog.FirstCellCenter[1] - (dialog.CellHeight / 2) + (row * dialog.RowPitch);
                var nameRect = Rectangle.FromLTRB(
                    topLeftX + dialog.NameRectOffset[0],
                    topLeftY + dialog.NameRectOffset[1],
                    topLeftX + dialog.NameRectOffset[2],
                    topLeftY + dialog.NameRectOffset[3]);
                var lines = FilterProbe.FindTextLineBands(bitmap, profile, nameRect);
                IReadOnlyList<Rectangle> regions = lines.Count > 0 ? lines : new[] { nameRect };
                var pixelRects = regions.Select(r => FilterProbe.ScaleRect(profile, bitmap.Size, r)).ToArray();
                var results = recognizer.Recognize(bitmap, pixelRects);
                var raw = string.Join(" ", results.Select(r => r.Text?.Trim() ?? string.Empty).Where(t => t.Length > 0));
                var key = DriveDiscFilterMatcher.MatchSetName(catalogs, raw);
                if (key is not null)
                {
                    keys.Add(key);
                }
                else if (!string.IsNullOrWhiteSpace(raw))
                {
                    Console.WriteLine($"        tile row {row} col {column} raw='{raw}'");
                }
            }
        }

        return keys;
    }

    private sealed class FakeTuneSource : ITuneActionSource
    {
        public string? CurrentSet { get; set; } = "WoodpeckerElectro";
        public TuneStepResult EnsureResult { get; set; } = TuneStepResult.Success();
        public TuneStepResult SelectSetResult { get; set; } = TuneStepResult.Success();
        public TuneStepResult PartitionResult { get; set; } = TuneStepResult.Success();
        public TuneStepResult OpenStatsResult { get; set; } = TuneStepResult.Success();
        public TuneStepResult MainStatResult { get; set; } = TuneStepResult.Success();
        public TuneStepResult SubstatsResult { get; set; } = TuneStepResult.Success();
        public TuneStepResult ConfirmStatsResult { get; set; } = TuneStepResult.Success();
        public TuneStepResult PressTuneResult { get; set; } = TuneStepResult.Success();
        public TuneStepResult AfterResult { get; set; } = TuneStepResult.Success();
        public TuneCostSnapshot? Cost { get; set; } = new(144, 3, "000144", "3");
        public List<string> Calls { get; } = new();
        public int CostCalls { get; private set; }
        public int SelectSetCalls { get; private set; }
        public int PartitionSlot { get; private set; } = -1;
        public int TuneCount { get; private set; } = -1;
        public string? After { get; private set; }
        public string? MainStat { get; private set; }
        public List<string> Substats { get; private set; } = new();

        public Task<TuneScreenKind> DetectScreenAsync(CancellationToken cancellationToken) => Task.FromResult(TuneScreenKind.CustomizationMain);

        public Task<TuneStepResult> EnsureCustomizationMainAsync(CancellationToken cancellationToken)
        {
            Calls.Add("ensure");
            return Task.FromResult(EnsureResult);
        }

        public Task<string?> ReadCurrentSetAsync(CancellationToken cancellationToken)
        {
            Calls.Add("readset");
            return Task.FromResult(CurrentSet);
        }

        public Task<TuneCostSnapshot?> ReadCostAsync(int count, CancellationToken cancellationToken)
        {
            Calls.Add("cost");
            CostCalls++;
            return Task.FromResult(Cost is null ? null : Cost with { Cost = count == 10 && Cost.Cost == 3 ? 30 : Cost.Cost });
        }

        public Task<TuneStepResult> SelectPartitionAsync(int slotNumber, CancellationToken cancellationToken)
        {
            Calls.Add("partition");
            PartitionSlot = slotNumber;
            return Task.FromResult(PartitionResult);
        }

        public Task<TuneStepResult> SelectSetAsync(string setKey, CancellationToken cancellationToken)
        {
            Calls.Add("setset");
            SelectSetCalls++;
            return Task.FromResult(SelectSetResult);
        }

        public Task<TuneStepResult> OpenStatsSelectionAsync(CancellationToken cancellationToken)
        {
            Calls.Add("openstats");
            return Task.FromResult(OpenStatsResult);
        }

        public Task<TuneStepResult> SelectMainStatAsync(string mainStatKey, CancellationToken cancellationToken)
        {
            Calls.Add("mainstat");
            MainStat = mainStatKey;
            return Task.FromResult(MainStatResult);
        }

        public Task<TuneStepResult> SetSubstatsAsync(IReadOnlyList<string> substatKeys, CancellationToken cancellationToken)
        {
            Calls.Add("substats");
            Substats = substatKeys.ToList();
            return Task.FromResult(SubstatsResult);
        }

        public Task<TuneStepResult> ConfirmStatsAsync(CancellationToken cancellationToken)
        {
            Calls.Add("confirmstats");
            return Task.FromResult(ConfirmStatsResult);
        }

        public Task<TuneStepResult> PressTuneAsync(int count, CancellationToken cancellationToken)
        {
            Calls.Add("presstune");
            TuneCount = count;
            return Task.FromResult(PressTuneResult);
        }

        public Task<TuneStepResult> ChooseAfterAsync(string after, CancellationToken cancellationToken)
        {
            Calls.Add("after");
            After = after;
            return Task.FromResult(AfterResult);
        }
    }

    private static async Task TestTuneExecutor()
    {
        DiscDto MakeTuneDisc(string slotKey = "4", string mainStat = "crit_", IEnumerable<string>? substats = null) => new()
        {
            Id = "t1",
            SetKey = "BunnyInWonderland",
            SlotKey = slotKey,
            MainStatKey = mainStat,
            Substats = (substats ?? new[] { "hp", "pen" }).Select(key => new DiscSubstatDto { Key = key }).ToList(),
            Location = "",
        };

        async Task<InstructionExecutionResult> Run(DriveDiscTuneExecutor executor, JobInstruction instruction, bool dryRun = false)
        {
            return await executor.ExecuteAsync(
                instruction,
                new InstructionExecutionContext("job-tune", 0, 1, dryRun),
                CancellationToken.None).ConfigureAwait(false);
        }

        // 1. Full flow: selects set, partition, main stat, substats, confirms, tunes, presses Return.
        var source = new FakeTuneSource();
        using (var executor = new DriveDiscTuneExecutor(source))
        {
            var instruction = new JobInstruction("t1", JobAction.Tune, MakeTuneDisc(), "", 1, "return");
            var result = await Run(executor, instruction);
            AssertEqual(InstructionOutcome.Success, result.Outcome, "tune happy path");
            AssertEqual("ensure,readset,setset,partition,openstats,mainstat,substats,confirmstats,cost,presstune,after", string.Join(",", source.Calls), "tune call order");
            AssertEqual(1, source.SelectSetCalls, "set selected when current differs");
            AssertEqual(4, source.PartitionSlot, "partition passed");
            AssertEqual("crit_", source.MainStat, "main stat passed");
            AssertEqual("hp,pen", string.Join(",", source.Substats), "substats passed");
            AssertEqual(1, source.TuneCount, "tune count passed");
            AssertEqual("return", source.After, "after passed");
            AssertContains(result.Message ?? "", "Tuning Results verified", "tune success message");
            AssertContains(result.Message ?? "", "cost 3 (balance before 144)", "tune success cost report");
        }

        // 1b. Partitions 1-3 have a fixed main stat: accepted, but no main-stat cell is clicked.
        var fixedMain = new FakeTuneSource();
        using (var executor = new DriveDiscTuneExecutor(fixedMain))
        {
            var instruction = new JobInstruction("t1", JobAction.Tune, MakeTuneDisc(slotKey: "1", mainStat: "hp", substats: new[] { "crit_" }), "", 1, "return");
            var result = await Run(executor, instruction);
            AssertEqual(InstructionOutcome.Success, result.Outcome, "fixed partition main stat accepted");
            AssertTrue(!fixedMain.Calls.Contains("mainstat"), "no main stat cell clicked on fixed partitions");
            AssertTrue(fixedMain.Calls.Contains("openstats") && fixedMain.Calls.Contains("substats"), "substats still selected on fixed partitions");
        }

        // 1c. Tune x10 with a selectable main stat fails closed before any game input.
        var x10Main = new FakeTuneSource();
        using (var executor = new DriveDiscTuneExecutor(x10Main))
        {
            var instruction = new JobInstruction("t1", JobAction.Tune, MakeTuneDisc(), "", 10, "return");
            var result = await Run(executor, instruction);
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "x10 with main stat is ui_error");
            AssertEqual(0, x10Main.Calls.Count, "x10 with main stat makes no source calls");
        }

        // 2. Current set already selected -> set selection skipped; random slot -> slot 0.
        var skipSet = new FakeTuneSource { CurrentSet = "BunnyInWonderland" };
        using (var executor = new DriveDiscTuneExecutor(skipSet))
        {
            var instruction = new JobInstruction("t1", JobAction.Tune, MakeTuneDisc(slotKey: "random", mainStat: "", substats: Array.Empty<string>()), "", 10, "again");
            var result = await Run(executor, instruction);
            AssertEqual(InstructionOutcome.Success, result.Outcome, "tune skip set");
            AssertEqual(0, skipSet.SelectSetCalls, "same set skipped");
            AssertEqual(0, skipSet.PartitionSlot, "random slot passed as 0");
            AssertEqual(10, skipSet.TuneCount, "x10 count passed");
            AssertEqual("again", skipSet.After, "again passed");
            AssertTrue(!skipSet.Calls.Contains("openstats"), "no stats screen when no stats requested");
        }

        // 3. Dry run sends no game input; on the customization main screen it reads the cost.
        var dry = new FakeTuneSource();
        using (var executor = new DriveDiscTuneExecutor(dry))
        {
            var result = await Run(executor, new JobInstruction("t1", JobAction.Tune, MakeTuneDisc(), "", 1, "return"), dryRun: true);
            AssertEqual(InstructionOutcome.Success, result.Outcome, "tune dry run");
            AssertTrue(dry.Calls.All(call => call == "cost"), "dry run makes no input calls");
            AssertEqual(1, dry.CostCalls, "dry run reads the cost once");
            AssertContains(result.Message ?? "", "dry-run", "dry run message");
            AssertContains(result.Message ?? "", "Tune x01 cost 3, tuning currency balance 144", "dry run cost report");
        }

        // 3b. Cost check before Tune: a shortfall stops before Tune is pressed.
        var shortfall = new FakeTuneSource { Cost = new TuneCostSnapshot(2, 3, "000002", "3") };
        using (var executor = new DriveDiscTuneExecutor(shortfall))
        {
            var result = await Run(executor, new JobInstruction("t1", JobAction.Tune, MakeTuneDisc(), "", 1, "return"));
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "insufficient tuning currency is ui_error");
            AssertTrue(!shortfall.Calls.Contains("presstune"), "no Tune click when the balance is below the cost");
            AssertContains(result.Message ?? "", "not enough tuning materials", "shortfall message");
        }

        // 3c. Unreadable cost/balance never blocks Tune and the job still succeeds.
        var unreadableCost = new FakeTuneSource { Cost = new TuneCostSnapshot(null, null, "?", "?") };
        using (var executor = new DriveDiscTuneExecutor(unreadableCost))
        {
            var result = await Run(executor, new JobInstruction("t1", JobAction.Tune, MakeTuneDisc(), "", 1, "return"));
            AssertEqual(InstructionOutcome.Success, result.Outcome, "unreadable cost still tunes");
            AssertTrue(unreadableCost.Calls.Contains("presstune"), "Tune pressed when cost is unreadable");
        }

        // 4. Failure at set selection stops before partition/tune.
        var setFail = new FakeTuneSource { SelectSetResult = TuneStepResult.UiError("set did not apply") };
        using (var executor = new DriveDiscTuneExecutor(setFail))
        {
            var result = await Run(executor, new JobInstruction("t1", JobAction.Tune, MakeTuneDisc(), "", 1, "return"));
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "set failure is ui_error");
            AssertTrue(!setFail.Calls.Contains("partition"), "no partition click after set failure");
            AssertTrue(!setFail.Calls.Contains("presstune"), "no tune after set failure");
        }

        // 5. OCR failure at substats maps to ocr_error and stops before Confirm/Tune.
        var subFail = new FakeTuneSource { SubstatsResult = TuneStepResult.OcrError("substats unreadable") };
        using (var executor = new DriveDiscTuneExecutor(subFail))
        {
            var result = await Run(executor, new JobInstruction("t1", JobAction.Tune, MakeTuneDisc(), "", 1, "return"));
            AssertEqual(InstructionOutcome.OcrError, result.Outcome, "substat OCR failure is ocr_error");
            AssertTrue(!subFail.Calls.Contains("confirmstats"), "no Confirm after substat failure");
            AssertTrue(!subFail.Calls.Contains("presstune"), "no tune after substat failure");
        }

        // 6. Tune results failure stops before after action.
        var tuneFail = new FakeTuneSource { PressTuneResult = TuneStepResult.UiError("results did not appear") };
        using (var executor = new DriveDiscTuneExecutor(tuneFail))
        {
            var result = await Run(executor, new JobInstruction("t1", JobAction.Tune, MakeTuneDisc(), "", 1, "return"));
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "results failure is ui_error");
            AssertTrue(!tuneFail.Calls.Contains("after"), "no after click after results failure");
        }

        // 7. Wrong action fails closed without input.
        var wrong = new FakeTuneSource();
        using (var executor = new DriveDiscTuneExecutor(wrong))
        {
            var result = await Run(executor, new JobInstruction("t1", JobAction.Lock, MakeTuneDisc(), ""));
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "wrong action is ui_error");
            AssertEqual(0, wrong.Calls.Count, "wrong action makes no source calls");
        }

        // 8. Composite executor routes Tune to the tune executor.
        var warehouseStub = new StubInstructionExecutor();
        var equipmentStub = new StubInstructionExecutor();
        var tuneStub = new StubInstructionExecutor();
        var composite = new ManagerInstructionExecutor(warehouseStub, equipmentStub, tuneStub);
        await composite.ExecuteAsync(
            new JobInstruction("t1", JobAction.Tune, MakeTuneDisc(), ""),
            new InstructionExecutionContext("job-c", 0, 1, false),
            CancellationToken.None).ConfigureAwait(false);
        AssertEqual(1, tuneStub.Calls, "Tune routed to the tune executor");
        AssertEqual(0, equipmentStub.Calls, "Tune not routed to the equipment executor");
        AssertEqual(0, warehouseStub.Calls, "Tune not routed to the warehouse executor");
    }

    private static async Task TestTuneServer()
    {
        var instructions = new List<JobInstruction>();
        using var host = TestHost.Start((instruction, context, ct) =>
        {
            lock (instructions)
            {
                instructions.Add(instruction);
            }

            return Task.FromResult(InstructionExecutionResult.Success());
        });

        var request = new TuneRequest
        {
            Tune = new()
            {
                new TuneInstruction
                {
                    Id = "tune-1",
                    SetKey = "BunnyInWonderland",
                    SlotKey = "4",
                    MainStatKey = "crit_",
                    Substats = new() { "hp", "pen" },
                    Count = 1,
                    After = "again",
                },
                new TuneInstruction
                {
                    Id = "tune-2",
                    SetKey = "WoodpeckerElectro",
                    SlotKey = "random",
                    MainStatKey = "",
                    Substats = new(),
                    Count = 10,
                    After = "",
                },
            },
        };
        var post = await SendAsync(host.Http, HttpMethod.Post, "/tune", JsonSerializer.Serialize(request));
        AssertEqual(202, post.Status, $"tune accepted ({post.Body})");
        using var accepted = JsonDocument.Parse(post.Body);
        AssertEqual(2, accepted.RootElement.GetProperty("total").GetInt32(), "tune total");
        var tuneJobId = accepted.RootElement.GetProperty("jobId").GetString()!;
        await WaitForCompletedAsync(host.Http, tuneJobId);
        var tuneResult = await GetJsonAsync(host.Http, $"/result?jobId={Uri.EscapeDataString(tuneJobId)}");
        var tuneResults = tuneResult.GetProperty("results");
        AssertEqual("tune-1", tuneResults[0].GetProperty("id").GetString(), "tune result id echoed (1)");
        AssertEqual("tune-2", tuneResults[1].GetProperty("id").GetString(), "tune result id echoed (2)");
        AssertEqual(2, instructions.Count, "tune instruction count");
        AssertEqual(JobAction.Tune, instructions[0].Action, "tune action");
        AssertEqual("BunnyInWonderland", instructions[0].Disc.SetKey, "tune set");
        AssertEqual("4", instructions[0].Disc.SlotKey, "tune slot");
        AssertEqual("crit_", instructions[0].Disc.MainStatKey, "tune main stat");
        AssertEqual("hp,pen", string.Join(",", instructions[0].Disc.Substats!.Select(s => s.Key)), "tune substats");
        AssertEqual(1, instructions[0].TuneCount, "tune x01 with main stat");
        AssertEqual("again", instructions[0].TuneAfter, "tune after again");
        AssertEqual("", instructions[1].Disc.SlotKey, "random slot normalized to empty");
        AssertEqual(10, instructions[1].TuneCount, "tune x10 with random main stat");
        AssertEqual("return", instructions[1].TuneAfter, "empty after normalized to return");

        // Validation errors -> 400.
        var badSet = await SendAsync(host.Http, HttpMethod.Post, "/tune",
            JsonSerializer.Serialize(new TuneRequest { Tune = new() { new TuneInstruction { Id = "a", SetKey = "NoSuchSet", SlotKey = "4" } } }));
        AssertEqual(400, badSet.Status, "unknown set 400");
        AssertContains(badSet.Body, "unknown disc set key", "unknown set message");

        var badSlot = await SendAsync(host.Http, HttpMethod.Post, "/tune",
            JsonSerializer.Serialize(new TuneRequest { Tune = new() { new TuneInstruction { Id = "a", SetKey = "BunnyInWonderland", SlotKey = "7" } } }));
        AssertEqual(400, badSlot.Status, "bad slot 400");
        AssertContains(badSlot.Body, "slotKey must be 1-6", "bad slot message");

        var badMain = await SendAsync(host.Http, HttpMethod.Post, "/tune",
            JsonSerializer.Serialize(new TuneRequest { Tune = new() { new TuneInstruction { Id = "a", SetKey = "BunnyInWonderland", SlotKey = "4", MainStatKey = "electric_dmg_" } } }));
        AssertEqual(400, badMain.Status, "main stat not valid for slot 400");
        AssertContains(badMain.Body, "not a main stat option for partition 4", "bad main stat message");

        // Partitions 1-3 have one fixed main stat each; another main stat is rejected.
        var fixedMainWrong = await SendAsync(host.Http, HttpMethod.Post, "/tune",
            JsonSerializer.Serialize(new TuneRequest { Tune = new() { new TuneInstruction { Id = "a", SetKey = "BunnyInWonderland", SlotKey = "1", MainStatKey = "crit_" } } }));
        AssertEqual(400, fixedMainWrong.Status, "wrong main stat on partition 1 rejected");
        AssertContains(fixedMainWrong.Body, "partition 1 has only one main stat", "fixed partition main stat message");

        var fixedSubstat = await SendAsync(host.Http, HttpMethod.Post, "/tune",
            JsonSerializer.Serialize(new TuneRequest { Tune = new() { new TuneInstruction { Id = "a", SetKey = "BunnyInWonderland", SlotKey = "1", Substats = new() { "hp" } } } }));
        AssertEqual(400, fixedSubstat.Status, "substat equal to fixed partition main stat rejected");
        AssertContains(fixedSubstat.Body, "equals the main stat", "fixed partition substat message");

        var randomFlatMain = await SendAsync(host.Http, HttpMethod.Post, "/tune",
            JsonSerializer.Serialize(new TuneRequest { Tune = new() { new TuneInstruction { Id = "a", SetKey = "BunnyInWonderland", SlotKey = "random", MainStatKey = "hp" } } }));
        AssertEqual(400, randomFlatMain.Status, "flat main stat on random rejected");
        AssertContains(randomFlatMain.Body, "not a main stat option for partitions 4-6", "random flat main stat message");

        var selectableMains = new TuneRequest
        {
            Tune = new()
            {
                new TuneInstruction { Id = "m4", SetKey = "BunnyInWonderland", SlotKey = "4", MainStatKey = "anomProf" },
                new TuneInstruction { Id = "m5", SetKey = "BunnyInWonderland", SlotKey = "5", MainStatKey = "pen_" },
                new TuneInstruction { Id = "m5e", SetKey = "BunnyInWonderland", SlotKey = "5", MainStatKey = "electric_dmg_" },
                new TuneInstruction { Id = "m6", SetKey = "BunnyInWonderland", SlotKey = "6", MainStatKey = "enerRegen_" },
                new TuneInstruction { Id = "mr", SetKey = "BunnyInWonderland", SlotKey = "random", MainStatKey = "crit_" },
                new TuneInstruction { Id = "m13", SetKey = "BunnyInWonderland", SlotKey = "2", Substats = new() { "hp" } },
                new TuneInstruction { Id = "m1", SetKey = "BunnyInWonderland", SlotKey = "1", MainStatKey = "hp" },
                new TuneInstruction { Id = "m2", SetKey = "BunnyInWonderland", SlotKey = "2", MainStatKey = "atk" },
                new TuneInstruction { Id = "m3", SetKey = "BunnyInWonderland", SlotKey = "3", MainStatKey = "def" },
                new TuneInstruction { Id = "m10", SetKey = "BunnyInWonderland", SlotKey = "4", MainStatKey = "", Count = 10 },
            },
        };
        AssertEqual(0, JobValidation.ValidateTune(selectableMains, GameCatalogs.LoadDefault()).Count, "valid tune main stats accepted");

        var countMain = await SendAsync(host.Http, HttpMethod.Post, "/tune",
            JsonSerializer.Serialize(new TuneRequest { Tune = new() { new TuneInstruction { Id = "a", SetKey = "BunnyInWonderland", SlotKey = "4", MainStatKey = "crit_", Count = 10 } } }));
        AssertEqual(400, countMain.Status, "tune x10 with main stat rejected");
        AssertContains(countMain.Body, "count must be 1 when a main stat is selected", "tune x10 with main stat message");

        var slot4Main = await SendAsync(host.Http, HttpMethod.Post, "/tune",
            JsonSerializer.Serialize(new TuneRequest { Tune = new() { new TuneInstruction { Id = "a", SetKey = "BunnyInWonderland", SlotKey = "4", MainStatKey = "atk" } } }));
        AssertEqual(400, slot4Main.Status, "flat ATK main stat rejected for slot 4");
        AssertContains(slot4Main.Body, "not a main stat option for partition 4", "flat main stat on slot message");

        var badSubstats = await SendAsync(host.Http, HttpMethod.Post, "/tune",
            JsonSerializer.Serialize(new TuneRequest { Tune = new() { new TuneInstruction { Id = "a", SetKey = "BunnyInWonderland", SlotKey = "4", MainStatKey = "crit_", Substats = new() { "hp", "pen", "def" } } } }));
        AssertEqual(400, badSubstats.Status, "three substats 400");
        AssertContains(badSubstats.Body, "at most 2 tune substats", "too many substats message");

        var sameStat = await SendAsync(host.Http, HttpMethod.Post, "/tune",
            JsonSerializer.Serialize(new TuneRequest { Tune = new() { new TuneInstruction { Id = "a", SetKey = "BunnyInWonderland", SlotKey = "4", MainStatKey = "crit_", Substats = new() { "crit_" } } } }));
        AssertEqual(400, sameStat.Status, "substat equals main stat 400");
        AssertContains(sameStat.Body, "equals the main stat", "substat equals main stat message");

        var badCount = await SendAsync(host.Http, HttpMethod.Post, "/tune",
            JsonSerializer.Serialize(new TuneRequest { Tune = new() { new TuneInstruction { Id = "a", SetKey = "BunnyInWonderland", SlotKey = "4", Count = 5 } } }));
        AssertEqual(400, badCount.Status, "bad count 400");
        AssertContains(badCount.Body, "count must be 1 or 10", "bad count message");

        var badAfter = await SendAsync(host.Http, HttpMethod.Post, "/tune",
            JsonSerializer.Serialize(new TuneRequest { Tune = new() { new TuneInstruction { Id = "a", SetKey = "BunnyInWonderland", SlotKey = "4", After = "nope" } } }));
        AssertEqual(400, badAfter.Status, "bad after 400");
        AssertContains(badAfter.Body, "after must be 'return' or 'again'", "bad after message");

        var unknownSub = await SendAsync(host.Http, HttpMethod.Post, "/tune",
            JsonSerializer.Serialize(new TuneRequest { Tune = new() { new TuneInstruction { Id = "a", SetKey = "BunnyInWonderland", SlotKey = "4", Substats = new() { "nope" } } } }));
        AssertEqual(400, unknownSub.Status, "unknown substat 400");
        AssertContains(unknownSub.Body, "unknown substat key", "unknown substat message");

        var empty = await SendAsync(host.Http, HttpMethod.Post, "/tune", "{}");
        AssertEqual(400, empty.Status, "empty tune 400");
        AssertContains(empty.Body, "at least one tune instruction", "empty tune message");

        var getTune = await SendAsync(host.Http, HttpMethod.Get, "/tune");
        AssertEqual(405, getTune.Status, "GET /tune 405");
    }

    private static void TestUpgradeUi(GameCatalogs catalogs)
    {
        AssertTrue(UpgradeUiText.LooksLikeEnhanceButton("Enhance"), "enhance button label");
        AssertTrue(!UpgradeUiText.LooksLikeEnhanceButton("Replace"), "replace is not enhance");
        AssertTrue(UpgradeUiText.LooksLikeAddUntilNextStage("Add until next stage"), "add label");
        AssertTrue(UpgradeUiText.LooksLikeAddUntilNextStage("Add until next\nstage"), "add label split");
        AssertTrue(!UpgradeUiText.LooksLikeAddUntilNextStage("Upgrade"), "upgrade is not add");
        AssertTrue(UpgradeUiText.LooksLikeUpgradeButton("Upgrade"), "upgrade label");
        AssertTrue(!UpgradeUiText.LooksLikeUpgradeButton("Add until next stage"), "add is not upgrade");
        AssertTrue(!UpgradeUiText.LooksLikeUpgradeButton("The Drive Disc has reached its upgrade limit."), "limit is not upgrade button");
        AssertTrue(UpgradeUiText.LooksLikeUpgradeLimit("The Drive Disc has reached its upgrade limit."), "limit text");
        AssertTrue(!UpgradeUiText.LooksLikeUpgradeLimit("Hold to add materials continuously"), "hint is not limit");
        AssertTrue(UpgradeUiText.LooksLikeUpgradeHint("Hold to add materials continuously"), "hint hold");
        AssertTrue(UpgradeUiText.LooksLikeUpgradeHint("Randomly boost 4 stat(s)"), "hint boost");
        AssertTrue(UpgradeUiText.LooksLikeUpgradeHint("1 new stat(s). Randomly boost 5 stat(s)"), "hint new stat");
        AssertTrue(UpgradeUiText.LooksLikeMax("MAX"), "max text");
        AssertTrue(!UpgradeUiText.LooksLikeMax("0 / 1440"), "xp is not max");
        AssertTrue(UpgradeUiText.TryParseLevel("15", out var parsed15) && parsed15 == 15, "parse 15");
        AssertTrue(UpgradeUiText.TryParseLevel("3", out var parsed3) && parsed3 == 3, "parse 3");
        AssertTrue(UpgradeUiText.TryParseLevel("0", out var parsed0) && parsed0 == 0, "parse 0");
        AssertTrue(!UpgradeUiText.TryParseLevel("MAX", out _), "MAX is not a level");
        AssertTrue(!UpgradeUiText.TryParseLevel("45800", out _), "big number is not a level");
        AssertTrue(UpgradeUiText.TryParseCounter("243/343", out var c1left, out var c1right) && c1left == 243 && c1right == 343, "parse material counter");
        AssertTrue(UpgradeUiText.TryParseCounter("12762676/68400Add", out var c2left, out var c2right) && c2left == 12762676 && c2right == 68400, "parse credits counter with OCR noise");
        AssertTrue(UpgradeUiText.TryParseCounter("12,762,676 / 68,400", out var c3left, out var c3right) && c3left == 12762676 && c3right == 68400, "parse credits counter with separators");
        AssertTrue(!UpgradeUiText.TryParseCounter("07298", out _, out _), "counter without slash is unreadable");
        AssertTrue(!UpgradeUiText.TryParseCounter("", out _, out _), "empty counter is unreadable");
        AssertTrue(UpgradeUiText.TryParseXp("0 / 1440", out var have0, out var need0) && have0 == 0 && need0 == 1440, "parse xp 0");
        AssertTrue(UpgradeUiText.TryParseXp("45800 / 7200", out var have1, out var need1) && have1 == 45800 && need1 == 7200, "parse xp 45800");
        AssertTrue(!UpgradeUiText.TryParseXp("MAX", out _, out _), "MAX is not xp");
        AssertTrue(!UpgradeUiText.LooksLikeUpgradeHint("for"), "short noise text is not a hint");
        AssertTrue(!UpgradeUiText.LooksLikeUpgradeHint("bed ic ok o t penhe e ou ug"), "slot list noise is not a hint");
        AssertTrue(!UpgradeUiText.LooksLikeUpgradeMenu("5LW.1575", "LV.15/15", "for"), "slot list screen (after the menu closes) is not the menu");
        AssertTrue(!UpgradeUiText.LooksLikeUpgradeMenu("poe", "igh Loca v", "bed ic ok o t penhe e ou ug"), "slot list noise is not the menu");
        AssertTrue(UpgradeUiText.LooksLikeUpgradeMenu("Add until next", "Upgrade", "Hold to add materials continuously"), "menu detectable (two-line Add label OCR)");
        AssertTrue(UpgradeUiText.LooksLikeUpgradeMenu("Add until next stage", "Upgrade", "Hold to add materials continuously"), "menu detectable");
        AssertTrue(UpgradeUiText.LooksLikeUpgradeMenu("", "Upgrade", ""), "menu detectable from upgrade button");
        AssertTrue(!UpgradeUiText.LooksLikeUpgradeMenu("", "", ""), "empty is not menu");

        var title = DiscPanelText.ParseTitle("Woodpecker Electro [6]");
        AssertEqual(6, title.Slot, "menu title slot");
        AssertEqual("WoodpeckerElectro", DriveDiscFilterMatcher.MatchSetName(catalogs, title.SetName), "menu title set match");

        var profile = ScanProfileFile.Load().ResolveRequired("agent-en-1920x1080");
        AssertTrue(profile.Upgrade is not null, "agent profile has upgrade layout");
        var upgrade = profile.Upgrade!;
        AssertEqual(4, upgrade.EnhanceButtonRect.Length, "enhance button rect");
        AssertEqual(4, upgrade.MenuTitleRect.Length, "menu title rect");
        AssertEqual(4, upgrade.CloseButtonRect.Length, "close button rect");
        AssertEqual(4, upgrade.LevelRect.Length, "level rect");
        AssertEqual(4, upgrade.XpRect.Length, "xp rect");
        AssertEqual(4, upgrade.PreviewLevelRect.Length, "preview level rect");
        AssertEqual(4, upgrade.StatusRect.Length, "status rect");
        AssertEqual(4, upgrade.AddButtonRect.Length, "add button rect");
        AssertEqual(4, upgrade.UpgradeButtonRect.Length, "upgrade button rect");
        AssertEqual(3, upgrade.MaterialRects.Count, "three material rects");
        AssertTrue(upgrade.MaterialRects.All(rect => rect.Length == 4), "material rects have 4 values");
        AssertEqual(4, upgrade.CreditsRect.Length, "credits rect");
    }

    private static void TestUpgradeMatch()
    {
        var expected = new DiscDto
        {
            Id = "u1",
            SetKey = "WoodpeckerElectro",
            SlotKey = "4",
            Rarity = "S",
            Level = 0,
            MainStatKey = "crit_",
            Substats = new List<DiscSubstatDto>(),
            Location = "ZhuYuan",
        };
        var observed = new ObservedDisc(
            "WoodpeckerElectro",
            "4",
            "S",
            12,
            "crit_",
            new[] { new ObservedSubstat("atk", 2), new ObservedSubstat("hp_", 1) });
        AssertTrue(DiscMatcher.MatchesForUpgrade(expected, observed), "set, slot, rarity and main stat match with any level and substats");
        AssertTrue(!DiscMatcher.MatchesForUpgrade(expected, observed with { SetKey = "ShockstarDisco" }), "other set rejected");
        AssertTrue(!DiscMatcher.MatchesForUpgrade(expected, observed with { SlotKey = "5" }), "other slot rejected");
        AssertTrue(!DiscMatcher.MatchesForUpgrade(expected, observed with { Rarity = "A" }), "other rarity rejected");
        AssertTrue(!DiscMatcher.MatchesForUpgrade(expected, observed with { MainStatKey = "atk_" }), "other main stat rejected");

        var withSubstats = new DiscDto
        {
            Id = "u2",
            SetKey = "WoodpeckerElectro",
            SlotKey = "4",
            Rarity = "S",
            Level = 0,
            MainStatKey = "crit_",
            Substats = new List<DiscSubstatDto> { new() { Key = "hp_", Upgrades = 1 }, new() { Key = "atk" } },
            Location = "ZhuYuan",
        };
        AssertTrue(DiscMatcher.MatchesForUpgrade(withSubstats, observed), "same substats (unordered, key-only entry) match");
        AssertTrue(!DiscMatcher.MatchesForUpgrade(withSubstats, observed with { Substats = new[] { new ObservedSubstat("atk", 2), new ObservedSubstat("hp_", 2) } }), "different substat upgrade count rejected");
        AssertTrue(!DiscMatcher.MatchesForUpgrade(withSubstats, observed with { Substats = new[] { new ObservedSubstat("atk", 2) } }), "different substat count rejected");
        AssertTrue(DiscMatcher.MatchesForUpgrade(expected, observed with { Level = 0, Substats = Array.Empty<ObservedSubstat>() }), "empty target substats match a disc with no substats");
    }

    private static void TestUpgradeValidation(GameCatalogs catalogs)
    {
        UpgradeRequest Make(UpgradeInstruction entry) => new() { Upgrade = new() { entry } };
        DiscDto EquippedDisc(string id = "u1", string slot = "4", string rarity = "S", int level = 3, string location = "ZhuYuan")
        {
            var disc = MakeDisc(id, slot, rarity, level, location: location);
            return disc;
        }

        AssertEqual(0, JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = EquippedDisc(), Location = "ZhuYuan" }), catalogs).Count, "valid upgrade");
        AssertEqual(0, JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = EquippedDisc(), Location = "" }), catalogs).Count, "location from disc owner");
        AssertEqual(0, JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = EquippedDisc(), Location = "ZhuYuan", TargetLevel = 6 }), catalogs).Count, "stage target level");
        AssertEqual(0, JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = EquippedDisc(rarity: "A"), Location = "ZhuYuan", TargetLevel = 12 }), catalogs).Count, "A-rank max target");
        AssertEqual(0, JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = EquippedDisc(rarity: "B"), Location = "ZhuYuan", TargetLevel = 9 }), catalogs).Count, "B-rank max target");
        AssertEqual(0, JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = EquippedDisc(level: 15), Location = "ZhuYuan" }), catalogs).Count, "max disc accepted (already_correct later)");

        AssertContains(string.Join(";", JobValidation.ValidateUpgrade(null, catalogs)), "JSON object", "null upgrade");
        AssertContains(string.Join(";", JobValidation.ValidateUpgrade(new UpgradeRequest(), catalogs)), "at least one upgrade instruction", "empty upgrade");
        AssertContains(string.Join(";", JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = null, Location = "ZhuYuan" }), catalogs)), "disc is required", "missing disc");
        AssertContains(string.Join(";", JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = EquippedDisc(), Location = "NoSuchAgent" }), catalogs)), "unknown location agent key", "unknown agent");
        AssertContains(string.Join(";", JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = EquippedDisc(location: ""), Location = "" }), catalogs)), "location is required", "missing location");
        AssertContains(string.Join(";", JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = EquippedDisc(), Location = "ZhuYuan", TargetLevel = 4 }), catalogs)), "not a stage level", "non-stage target");
        AssertContains(string.Join(";", JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = EquippedDisc(rarity: "A"), Location = "ZhuYuan", TargetLevel = 15 }), catalogs)), "exceeds the A-rank cap of 12", "above rarity cap");
        AssertContains(string.Join(";", JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = EquippedDisc(), Location = "ZhuYuan", TargetLevel = -3 }), catalogs)), "targetLevel must be 0", "negative target");
        var dup = new UpgradeRequest
        {
            Upgrade = new()
            {
                new UpgradeInstruction { Disc = EquippedDisc("same"), Location = "ZhuYuan" },
                new UpgradeInstruction { Disc = EquippedDisc("same"), Location = "ZhuYuan" },
            },
        };
        AssertContains(string.Join(";", JobValidation.ValidateUpgrade(dup, catalogs)), "duplicate instruction id", "duplicate ids");
        var badDisc = EquippedDisc();
        badDisc.SetKey = "";
        AssertContains(string.Join(";", JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = badDisc, Location = "ZhuYuan" }), catalogs)), "setKey is required", "invalid disc");

        var noSubstats = EquippedDisc();
        noSubstats.Substats = new();
        AssertEqual(0, JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = noSubstats, Location = "ZhuYuan" }), catalogs).Count, "substats are optional for upgrade");
        var unequipped = EquippedDisc(location: "");
        AssertEqual(0, JobValidation.ValidateUpgrade(Make(new UpgradeInstruction { Disc = unequipped, Location = "ZhuYuan" }), catalogs).Count, "unequipped disc accepted with an agent location");
    }

    private sealed class FakeUpgradeSource : IUpgradeActionSource
    {
        public EquipTargetResult FindResult { get; set; } = EquipTargetResult.FoundResult();
        public int FindCalls { get; private set; }
        public string? LastFindAgent { get; private set; }
        public int LastFindSlot { get; private set; }
        public bool LastApplyFilter { get; private set; }
        public EquipActionButton Button { get; set; } = EquipActionButton.Remove;
        public int Clears { get; private set; }
        public UpgradeStepResult OpenResult { get; set; } = UpgradeStepResult.Success();
        public UpgradeStepResult AddResult { get; set; } = UpgradeStepResult.Success();
        public UpgradeStepResult UpgradeClickResult { get; set; } = UpgradeStepResult.Success();
        public UpgradeStepResult CloseResult { get; set; } = UpgradeStepResult.Success();
        public bool MenuOpen { get; set; }
        public bool MenuClosesAfterUpgrade { get; set; }
        public bool UpgradeDoesNotRaiseLevel { get; set; }
        public int AddStep { get; set; } = 3;
        public int MaterialsLeft { get; set; } = 20;
        public int MaxLevel { get; set; } = 15;
        public string TitleText { get; set; } = "Woodpecker Electro [4]";
        public string? SetKey { get; set; } = "WoodpeckerElectro";
        public int? SlotNumber { get; set; } = 4;
        public int CurrentLevel { get; set; } = 3;
        public int PreviewLevel { get; set; } = 3;
        public bool AtLimit { get; set; }
        public string XpText { get; set; } = "0 / 1440";
        public string StatusText { get; set; } = "Hold to add materials continuously";
        public string AddButtonText { get; set; } = "Add until next stage";
        public string UpgradeButtonText { get; set; } = "Upgrade";
        public List<string> MaterialTexts { get; set; } = new() { "0/343", "0/133", "0/298" };
        public string CreditsText { get; set; } = "12762676/0";
        public ZodMaterials? LiveMaterials { get; set; } = new()
        {
            Dennies = 12762676,
            MoldedPlatingAgent = 343,
            CrystallizedPlatingAgent = 133,
            EtherPlatingAgent = 298,
        };
        public List<string> Calls { get; } = new();
        public int OpenCalls { get; private set; }
        public int AddCalls { get; private set; }
        public int UpgradeCalls { get; private set; }
        /// <summary>Fake animation frames read once after the next Add press (preview counting up).</summary>
        public int[] AddAnimationFrames { get; set; } = Array.Empty<int>();
        private readonly Queue<int> _animationQueue = new();

        public Task<EquipTargetResult> FindTargetDiscAsync(string agentKey, int slotNumber, DiscDto target, bool applyFilter, CancellationToken cancellationToken)
        {
            FindCalls++;
            LastFindAgent = agentKey;
            LastFindSlot = slotNumber;
            LastApplyFilter = applyFilter;
            return Task.FromResult(FindResult);
        }

        public Task<EquipActionButton> ReadActionButtonAsync(CancellationToken cancellationToken) => Task.FromResult(Button);

        public Task<bool> ClearFilterAsync(CancellationToken cancellationToken)
        {
            Clears++;
            return Task.FromResult(true);
        }

        public Task<UpgradeStepResult> OpenEnhanceMenuAsync(CancellationToken cancellationToken)
        {
            Calls.Add("enhance");
            OpenCalls++;
            if (OpenResult.Ok)
            {
                MenuOpen = true;
            }

            return Task.FromResult(OpenResult);
        }

        public Task<UpgradeMenuSnapshot?> ReadUpgradeMenuAsync(CancellationToken cancellationToken)
        {
            if (!MenuOpen)
            {
                return Task.FromResult<UpgradeMenuSnapshot?>(null);
            }

            var preview = _animationQueue.Count > 0 ? _animationQueue.Dequeue() : PreviewLevel;
            var materials = MaterialTexts
                .Select(text => UpgradeUiText.TryParseCounter(text, out var selected, out var owned)
                    ? new UpgradeMaterialCounter(text, selected, owned)
                    : new UpgradeMaterialCounter(text, null, null))
                .ToList();
            long? creditsOwned = null;
            long? creditsRequired = null;
            if (UpgradeUiText.TryParseCounter(CreditsText, out var ownedCredits, out var requiredCredits))
            {
                creditsOwned = ownedCredits;
                creditsRequired = requiredCredits;
            }

            var snapshot = new UpgradeMenuSnapshot(
                TitleText,
                SetKey,
                SlotNumber,
                CurrentLevel,
                preview,
                XpText,
                StatusText,
                AddButtonText,
                UpgradeButtonText,
                AtLimit,
                materials,
                CreditsText,
                creditsOwned,
                creditsRequired);
            return Task.FromResult<UpgradeMenuSnapshot?>(snapshot);
        }

        public Task<UpgradeStepResult> PressAddUntilNextStageAsync(CancellationToken cancellationToken)
        {
            Calls.Add("add");
            AddCalls++;
            if (!AddResult.Ok)
            {
                return Task.FromResult(AddResult);
            }

            if (MaterialsLeft > 0 && PreviewLevel < MaxLevel)
            {
                MaterialsLeft--;
                PreviewLevel = Math.Min(MaxLevel, PreviewLevel + AddStep);
                XpText = $"{PreviewLevel * 1000} / 7200";
                StatusText = "Randomly boost 4 stat(s)";
                foreach (var frame in AddAnimationFrames)
                {
                    _animationQueue.Enqueue(frame);
                }

                AddAnimationFrames = Array.Empty<int>();
            }

            return Task.FromResult(UpgradeStepResult.Success());
        }

        public Task<UpgradeStepResult> PressUpgradeAsync(CancellationToken cancellationToken)
        {
            Calls.Add("upgrade");
            UpgradeCalls++;
            if (!UpgradeClickResult.Ok)
            {
                return Task.FromResult(UpgradeClickResult);
            }

            if (!UpgradeDoesNotRaiseLevel && PreviewLevel > CurrentLevel)
            {
                CurrentLevel = PreviewLevel;
                if (MenuClosesAfterUpgrade)
                {
                    MenuOpen = false;
                    return Task.FromResult(UpgradeStepResult.Success());
                }

                PreviewLevel = CurrentLevel;
                XpText = "0 / 1440";
                StatusText = CurrentLevel >= MaxLevel ? "The Drive Disc has reached its upgrade limit." : "Hold to add materials continuously";
                AtLimit = CurrentLevel >= MaxLevel;
            }

            return Task.FromResult(UpgradeStepResult.Success());
        }

        public Task<UpgradeStepResult> CloseUpgradeMenuAsync(CancellationToken cancellationToken)
        {
            Calls.Add("close");
            if (CloseResult.Ok)
            {
                MenuOpen = false;
            }

            return Task.FromResult(CloseResult);
        }
    }

    private static async Task TestUpgradeExecutor()
    {
        DiscDto MakeUpgradeDisc(string slot = "4", string rarity = "S", int level = 0, string location = "ZhuYuan")
        {
            var disc = MakeDisc("up1", slot, rarity, level, location: location);
            disc.SetKey = "WoodpeckerElectro";
            return disc;
        }

        DiscUpgradeExecutor MakeExecutor(FakeUpgradeSource source, bool useFilter = true)
        {
            return new DiscUpgradeExecutor(source, (_, _) => Task.CompletedTask)
            {
                UseInGameFilters = useFilter,
                InitialReadTimeoutMs = 40,
                MenuTimeoutMs = 40,
                AddChangeTimeoutMs = 20,
                UpgradeResultTimeoutMs = 30,
                MenuClosedConfirmMs = 0,
                PollIntervalMs = 1,
                LiveMaterialsProvider = () => source.LiveMaterials,
            };
        }

        async Task<InstructionExecutionResult> Run(
            DiscUpgradeExecutor executor,
            JobInstruction instruction,
            bool dryRun = false)
        {
            return await executor.ExecuteAsync(
                instruction,
                new InstructionExecutionContext("job-upgrade", 0, 1, dryRun),
                CancellationToken.None).ConfigureAwait(false);
        }

        // 1. Level 0 -> 15: Add until next stage is pressed once per stage, then one Upgrade.
        var source = new FakeUpgradeSource { CurrentLevel = 0, PreviewLevel = 0, MaterialsLeft = 10 };
        using (var executor = MakeExecutor(source))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(level: 0), "ZhuYuan"));
            AssertEqual(InstructionOutcome.Success, result.Outcome, "upgrade 0 -> 15 happy path");
            AssertEqual(5, source.AddCalls, "five Add until next stage presses for five stages");
            AssertEqual(1, source.UpgradeCalls, "one Upgrade click applies all added materials");
            AssertEqual(15, source.CurrentLevel, "disc reaches level 15");
            AssertEqual("enhance,add,add,add,add,add,upgrade,close", string.Join(",", source.Calls), "upgrade call order");
            AssertEqual(1, source.Clears, "filter cleared after job");
            AssertContains(result.Message ?? "", "from level 0 to level 15", "upgrade success message");
            AssertContains(result.Message ?? "", "EXP materials used [0, 0, 0]", "upgrade material consumption report");
            AssertContains(result.Message ?? "", "Credits used 0", "upgrade credits consumption report");
        }

        // 2. Explicit stage target: level 3 -> 6 (one Add press, one Upgrade).
        var stage = new FakeUpgradeSource { CurrentLevel = 3, PreviewLevel = 3 };
        using (var executor = MakeExecutor(stage))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(level: 3), "ZhuYuan", UpgradeTargetLevel: 6));
            AssertEqual(InstructionOutcome.Success, result.Outcome, "upgrade to next stage");
            AssertEqual(6, stage.CurrentLevel, "disc reaches next stage level 6");
            AssertEqual(1, stage.AddCalls, "one Add press for one stage");
            AssertEqual(1, stage.UpgradeCalls, "one Upgrade click");
            AssertEqual("enhance,add,upgrade,close", string.Join(",", stage.Calls), "stage call order");
        }

        // 3. Already at max (level 15): already_correct, no Add/Upgrade click.
        var maxed = new FakeUpgradeSource { CurrentLevel = 15, PreviewLevel = 15, AtLimit = true, StatusText = "The Drive Disc has reached its upgrade limit.", XpText = "MAX" };
        using (var executor = MakeExecutor(maxed))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(level: 15), "ZhuYuan"));
            AssertEqual(InstructionOutcome.AlreadyCorrect, result.Outcome, "max disc is already_correct");
            AssertEqual(0, maxed.AddCalls, "no Add click on a max disc");
            AssertEqual(0, maxed.UpgradeCalls, "no Upgrade click on a max disc");
            AssertEqual("enhance,close", string.Join(",", maxed.Calls), "max disc closes the menu");
        }

        // 4. Already at the requested target level (disc level 9, target 9).
        var atTarget = new FakeUpgradeSource { CurrentLevel = 9, PreviewLevel = 9 };
        using (var executor = MakeExecutor(atTarget))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(level: 9), "ZhuYuan", UpgradeTargetLevel: 9));
            AssertEqual(InstructionOutcome.AlreadyCorrect, result.Outcome, "disc at target level is already_correct");
            AssertEqual(0, atTarget.AddCalls, "no Add click when target is reached");
            AssertEqual(0, atTarget.UpgradeCalls, "no Upgrade click when target is reached");
        }

        // 5. Location falls back to the disc owner; A-rank disc defaults to its cap of 12.
        var fallback = new FakeUpgradeSource { CurrentLevel = 3, PreviewLevel = 3, MaxLevel = 12 };
        using (var executor = MakeExecutor(fallback))
        {
            var disc = MakeUpgradeDisc(rarity: "A", level: 3, location: "Ellen");
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, disc, ""));
            AssertEqual(InstructionOutcome.Success, result.Outcome, "owner fallback upgrade");
            AssertEqual("Ellen", fallback.LastFindAgent, "owner used as location");
            AssertEqual(12, fallback.CurrentLevel, "A-rank disc reaches its cap of 12");
            AssertContains(result.Message ?? "", "to level 12", "A-rank upgrade message");
        }

        // 6. Non-equipped disc (slot list action button shows Replace) can be upgraded too.
        var notEquipped = new FakeUpgradeSource { Button = EquipActionButton.Replace, CurrentLevel = 3, PreviewLevel = 3 };
        using (var executor = MakeExecutor(notEquipped))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(level: 3), "ZhuYuan", UpgradeTargetLevel: 6));
            AssertEqual(InstructionOutcome.Success, result.Outcome, "non-equipped disc is upgraded");
            AssertEqual(1, notEquipped.OpenCalls, "Enhance clicked for a non-equipped disc");
            AssertEqual(6, notEquipped.CurrentLevel, "non-equipped disc reaches the target level");
        }

        // 6b. Unreadable action button (no disc selected or OCR failed) -> ocr_error, no Enhance click.
        var unknownButton = new FakeUpgradeSource { Button = EquipActionButton.Unknown };
        using (var executor = MakeExecutor(unknownButton))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(), "ZhuYuan"));
            AssertEqual(InstructionOutcome.OcrError, result.Outcome, "unreadable action button is ocr_error");
            AssertEqual(0, unknownButton.OpenCalls, "no Enhance click when the action button is unreadable");
        }

        // 7. Disc not found -> not_found.
        var notFound = new FakeUpgradeSource { FindResult = EquipTargetResult.NotFound("not in list") };
        using (var executor = MakeExecutor(notFound))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(), "ZhuYuan"));
            AssertEqual(InstructionOutcome.NotFound, result.Outcome, "disc not found");
        }

        // 8. Dry run verifies the equipped disc, opens the Enhance menu read-only for the cost
        // check, clicks no Add/Upgrade button and closes the menu.
        var dry = new FakeUpgradeSource();
        using (var executor = MakeExecutor(dry))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(), "ZhuYuan"), dryRun: true);
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "dry run reports verify-only");
            AssertEqual(1, dry.OpenCalls, "dry run opens the Enhance menu for the cost check");
            AssertEqual(0, dry.AddCalls, "dry run clicks no Add button");
            AssertEqual(0, dry.UpgradeCalls, "dry run clicks no Upgrade button");
            AssertTrue(dry.Calls.Contains("close"), "dry run closes the Enhance menu");
            AssertEqual(0, dry.Clears, "dry run does not use the filter");
            AssertEqual(false, dry.LastApplyFilter, "dry run passes filter off");
            AssertContains(result.Message ?? "", "Dry run", "dry run message");
            AssertContains(result.Message ?? "", "EXP materials owned [343, 133, 298]", "dry run material balance");
            AssertContains(result.Message ?? "", "Credits owned 12762676", "dry run credits balance");
        }

        // 8b. Cost check before Upgrade: a material shortage stops before Upgrade is clicked.
        var materialShortage = new FakeUpgradeSource { MaterialTexts = new() { "400/343", "0/133", "0/298" } };
        using (var executor = MakeExecutor(materialShortage))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(), "ZhuYuan"));
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "material shortage is ui_error");
            AssertEqual(0, materialShortage.UpgradeCalls, "no Upgrade click when a material is short");
            AssertContains(result.Message ?? "", "not enough materials", "material shortage message");
            AssertContains(result.Message ?? "", "Upgrade was not clicked", "material shortage no-click note");
        }

        // 8c. Cost check before Upgrade: a Credits shortage from the live feed stops before Upgrade is clicked.
        var creditShortage = new FakeUpgradeSource
        {
            CreditsText = "12762676/68400",
            LiveMaterials = new ZodMaterials
            {
                Dennies = 100,
                MoldedPlatingAgent = 343,
                CrystallizedPlatingAgent = 133,
                EtherPlatingAgent = 298,
            },
        };
        using (var executor = MakeExecutor(creditShortage))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(), "ZhuYuan"));
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "credit shortage is ui_error");
            AssertEqual(0, creditShortage.UpgradeCalls, "no Upgrade click when Credits are short");
            AssertContains(result.Message ?? "", "Credits need 68400 but only 100 is owned", "credit shortage message");
        }

        // 8d. The on-screen Credits balance is misread (issue #1): the live export balance decides.
        var misreadCredits = new FakeUpgradeSource { CreditsText = "43688/45000" };
        using (var executor = MakeExecutor(misreadCredits))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(), "ZhuYuan", UpgradeTargetLevel: 6));
            AssertEqual(InstructionOutcome.Success, result.Outcome, "live Credits balance is used instead of OCR");
            AssertEqual(1, misreadCredits.UpgradeCalls, "Upgrade clicked when the live balance covers the cost");
        }

        // 8e. No live material balance: the OCR-owned balances never block the upgrade.
        var noLive = new FakeUpgradeSource
        {
            MaterialTexts = new() { "400/1", "0/1", "0/1" },
            CreditsText = "1/684000",
            LiveMaterials = null,
        };
        using (var executor = MakeExecutor(noLive))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(), "ZhuYuan", UpgradeTargetLevel: 6));
            AssertEqual(InstructionOutcome.Success, result.Outcome, "missing live balance does not block on OCR");
            AssertEqual(1, noLive.UpgradeCalls, "Upgrade clicked without a live balance");
        }

        // 9. The Enhance menu shows a different disc (stale fingerprint) -> ui_error, no menu clicks.
        var wrongDisc = new FakeUpgradeSource { TitleText = "Swing Jazz [6]", SetKey = null, SlotNumber = 6 };
        using (var executor = MakeExecutor(wrongDisc))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(), "ZhuYuan"));
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "wrong disc in Enhance menu is ui_error");
            AssertEqual(0, wrongDisc.AddCalls, "no Add click on a wrong disc");
            AssertEqual(0, wrongDisc.UpgradeCalls, "no Upgrade click on a wrong disc");
            AssertContains(result.Message ?? "", "instead of", "wrong disc message");
        }

        // 9b. Menu title OCR loses the bracket slot: the set still matches, so upgrade proceeds.
        var slotlessTitle = new FakeUpgradeSource
        {
            TitleText = "Monument of the Star[",
            SetKey = "MonumentOfTheStar",
            SlotNumber = null,
            CurrentLevel = 0,
            PreviewLevel = 0,
            AddStep = 3,
            MaxLevel = 15,
        };
        var monumentDisc = MakeUpgradeDisc(slot: "2", level: 0);
        monumentDisc.SetKey = "MonumentOfTheStar";
        using (var executor = MakeExecutor(slotlessTitle))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, monumentDisc, "ZhuYuan", UpgradeTargetLevel: 3));
            AssertEqual(InstructionOutcome.Success, result.Outcome, "slotless OCR title accepted when set matches");
            AssertEqual(3, slotlessTitle.CurrentLevel, "disc upgraded to level 3");
        }

        // 10. No materials: Add clicks do not change the menu -> ui_error before any Upgrade click.
        var noMaterials = new FakeUpgradeSource { CurrentLevel = 3, PreviewLevel = 3, MaterialsLeft = 0 };
        using (var executor = MakeExecutor(noMaterials))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(level: 3), "ZhuYuan"));
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "no materials is ui_error");
            AssertEqual(0, noMaterials.UpgradeCalls, "no Upgrade click when no EXP was added");
            AssertContains(result.Message ?? "", "no EXP materials could be added", "no materials message");
        }

        // 11. Upgrade click does not raise the level (retried once) -> ui_error.
        var stuck = new FakeUpgradeSource { UpgradeDoesNotRaiseLevel = true };
        using (var executor = MakeExecutor(stuck))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(level: 3), "ZhuYuan", UpgradeTargetLevel: 6));
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "Upgrade with no level change is ui_error");
            AssertEqual(2, stuck.UpgradeCalls, "Upgrade click retried once");
            AssertContains(result.Message ?? "", "did not raise the disc level", "stuck upgrade message");
        }

        // 12. The game closes the Enhance menu after Upgrade: Enhance is opened again to verify the level.
        var closes = new FakeUpgradeSource { CurrentLevel = 0, PreviewLevel = 0, MenuClosesAfterUpgrade = true, MaterialsLeft = 1 };
        using (var executor = MakeExecutor(closes))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(level: 0), "ZhuYuan", UpgradeTargetLevel: 3));
            AssertEqual(InstructionOutcome.Success, result.Outcome, "menu closing after Upgrade is handled");
            AssertEqual(2, closes.OpenCalls, "Enhance clicked again after menu closed");
            AssertEqual(3, closes.CurrentLevel, "disc reaches level 3");
        }

        // 13. Two Upgrade rounds when each Upgrade only applies one stage.
        var twoRounds = new FakeUpgradeSource { CurrentLevel = 0, PreviewLevel = 0, MaxLevel = 15, AddStep = 3, MaterialsLeft = 10, UpgradeDoesNotRaiseLevel = false };
        using (var executor = MakeExecutor(twoRounds))
        {
            // Target level 3 then continue: simulate a disc at level 3 upgraded to 15 by limiting PreviewLevel progress per press.
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(level: 3), "ZhuYuan", UpgradeTargetLevel: 9));
            AssertEqual(InstructionOutcome.Success, result.Outcome, "0 -> 15 loop with stage targets");
            AssertEqual(1, twoRounds.UpgradeCalls, "all stages added then one Upgrade when preview reaches target");
        }

        // 13b. Preview animation frames after Add: the executor waits for the menu to settle
        //      instead of reading an intermediate number and pressing Add again.
        var animated = new FakeUpgradeSource { CurrentLevel = 3, PreviewLevel = 3, AddStep = 3, AddAnimationFrames = new[] { 4, 5 } };
        using (var executor = MakeExecutor(animated))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(level: 3), "ZhuYuan", UpgradeTargetLevel: 9));
            AssertEqual(InstructionOutcome.Success, result.Outcome, "animated preview settles before Upgrade");
            AssertEqual(9, animated.CurrentLevel, "target 9 reached, no overshoot from animation frames");
            AssertEqual(2, animated.AddCalls, "two Add presses (3 -> 6 -> 9)");
            AssertEqual(1, animated.UpgradeCalls, "one Upgrade click");
        }

        // 13c. Add fills materials above the target level: fail closed before clicking Upgrade.
        var overshoot = new FakeUpgradeSource { CurrentLevel = 3, PreviewLevel = 3, AddStep = 6 };
        using (var executor = MakeExecutor(overshoot))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(level: 3), "ZhuYuan", UpgradeTargetLevel: 6));
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "preview above target is ui_error");
            AssertEqual(0, overshoot.UpgradeCalls, "no Upgrade click when preview exceeds target");
            AssertEqual(3, overshoot.CurrentLevel, "disc level stays unchanged");
            AssertContains(result.Message ?? "", "above the target level", "overshoot message");
        }

        // 13d. One level above the target is accepted and Upgrade is clicked.
        var oneAbove = new FakeUpgradeSource { CurrentLevel = 0, PreviewLevel = 0, AddStep = 4, MaxLevel = 15 };
        using (var executor = MakeExecutor(oneAbove))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(level: 0), "ZhuYuan", UpgradeTargetLevel: 3));
            AssertEqual(InstructionOutcome.Success, result.Outcome, "preview one level above target is accepted");
            AssertEqual(1, oneAbove.UpgradeCalls, "Upgrade clicked when preview is one level above target");
            AssertEqual(4, oneAbove.CurrentLevel, "disc reaches level 4");
        }

        // 14. Wrong action fails closed without input.
        var wrong = new FakeUpgradeSource();
        using (var executor = MakeExecutor(wrong))
        {
            var result = await Run(executor, new JobInstruction("up1", JobAction.Lock, MakeUpgradeDisc(), "ZhuYuan"));
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "wrong action is ui_error");
            AssertEqual(0, wrong.Calls.Count, "wrong action makes no source calls");
        }

        // 15. Composite executor routes Upgrade to the upgrade executor.
        var warehouseStub = new StubInstructionExecutor();
        var equipmentStub = new StubInstructionExecutor();
        var tuneStub = new StubInstructionExecutor();
        var upgradeStub = new StubInstructionExecutor();
        var composite = new ManagerInstructionExecutor(warehouseStub, equipmentStub, tuneStub, upgradeStub);
        await composite.ExecuteAsync(
            new JobInstruction("up1", JobAction.Upgrade, MakeUpgradeDisc(), "ZhuYuan"),
            new InstructionExecutionContext("job-c", 0, 1, false),
            CancellationToken.None).ConfigureAwait(false);
        AssertEqual(1, upgradeStub.Calls, "Upgrade routed to the upgrade executor");
        AssertEqual(0, tuneStub.Calls, "Upgrade not routed to the tune executor");
        AssertEqual(0, equipmentStub.Calls, "Upgrade not routed to the equip executor");
        AssertEqual(0, warehouseStub.Calls, "Upgrade not routed to the warehouse executor");
    }

    private static async Task TestUpgradeServer()
    {
        var instructions = new List<JobInstruction>();
        using var host = TestHost.Start((instruction, context, ct) =>
        {
            lock (instructions)
            {
                instructions.Add(instruction);
            }

            return Task.FromResult(InstructionExecutionResult.Success());
        });

        var disc = MakeDisc("up-1", "4", "S", 3, location: "ZhuYuan");
        var second = MakeDisc("up-2", "5", "A", 0, location: "Ellen");
        var request = new UpgradeRequest
        {
            Upgrade = new()
            {
                new UpgradeInstruction { Disc = disc, Location = "ZhuYuan", TargetLevel = 6 },
                new UpgradeInstruction { Disc = second, Location = "" },
            },
        };
        var post = await SendAsync(host.Http, HttpMethod.Post, "/upgrade", JsonSerializer.Serialize(request));
        AssertEqual(202, post.Status, $"upgrade accepted ({post.Body})");
        using var accepted = JsonDocument.Parse(post.Body);
        AssertEqual(2, accepted.RootElement.GetProperty("total").GetInt32(), "upgrade total");
        var upgradeJobId = accepted.RootElement.GetProperty("jobId").GetString()!;
        await WaitForCompletedAsync(host.Http, upgradeJobId);
        var upgradeResult = await GetJsonAsync(host.Http, $"/result?jobId={Uri.EscapeDataString(upgradeJobId)}");
        var upgradeResults = upgradeResult.GetProperty("results");
        AssertEqual("up-1", upgradeResults[0].GetProperty("id").GetString(), "upgrade result id echoed (1)");
        AssertEqual("up-2", upgradeResults[1].GetProperty("id").GetString(), "upgrade result id echoed (2)");
        AssertEqual(2, instructions.Count, "upgrade instruction count");
        AssertEqual(JobAction.Upgrade, instructions[0].Action, "upgrade action");
        AssertEqual("ZhuYuan", instructions[0].TargetLocation, "upgrade location");
        AssertEqual(6, instructions[0].UpgradeTargetLevel, "upgrade target level");
        AssertEqual("Ellen", instructions[1].TargetLocation, "upgrade location from disc owner");
        AssertEqual(0, instructions[1].UpgradeTargetLevel, "empty target level means rarity max");

        var badTarget = await SendAsync(host.Http, HttpMethod.Post, "/upgrade",
            JsonSerializer.Serialize(new UpgradeRequest { Upgrade = new() { new UpgradeInstruction { Disc = MakeDisc("b1", "4", "S", 3, location: "ZhuYuan"), Location = "ZhuYuan", TargetLevel = 5 } } }));
        AssertEqual(400, badTarget.Status, "non-stage target 400");
        AssertContains(badTarget.Body, "not a stage level", "non-stage target message");

        var badCap = await SendAsync(host.Http, HttpMethod.Post, "/upgrade",
            JsonSerializer.Serialize(new UpgradeRequest { Upgrade = new() { new UpgradeInstruction { Disc = MakeDisc("b2", "4", "A", 3, location: "ZhuYuan"), Location = "ZhuYuan", TargetLevel = 15 } } }));
        AssertEqual(400, badCap.Status, "target above rarity cap 400");
        AssertContains(badCap.Body, "exceeds the A-rank cap", "rarity cap message");

        var noLocation = await SendAsync(host.Http, HttpMethod.Post, "/upgrade",
            JsonSerializer.Serialize(new UpgradeRequest { Upgrade = new() { new UpgradeInstruction { Disc = MakeDisc("b3", "4", "S", 3, location: ""), Location = "" } } }));
        AssertEqual(400, noLocation.Status, "missing location 400");
        AssertContains(noLocation.Body, "location is required", "missing location message");

        var badAgent = await SendAsync(host.Http, HttpMethod.Post, "/upgrade",
            JsonSerializer.Serialize(new UpgradeRequest { Upgrade = new() { new UpgradeInstruction { Disc = MakeDisc("b4", "4", "S", 3, location: "ZhuYuan"), Location = "NoSuchAgent" } } }));
        AssertEqual(400, badAgent.Status, "unknown agent 400");
        AssertContains(badAgent.Body, "unknown location agent key", "unknown agent message");

        var empty = await SendAsync(host.Http, HttpMethod.Post, "/upgrade", "{}");
        AssertEqual(400, empty.Status, "empty upgrade 400");
        AssertContains(empty.Body, "at least one upgrade instruction", "empty upgrade message");

        var getUpgrade = await SendAsync(host.Http, HttpMethod.Get, "/upgrade");
        AssertEqual(405, getUpgrade.Status, "GET /upgrade 405");
    }

    private static void TestDismantleUi()
    {
        // Storage tab titles: another tab (W-Engine Storage) must not be taken for Drive Disc Storage.
        AssertTrue(DismantleUiText.LooksLikeStorageTabTitle("W-Engine Storage [312/2000]"), "w-engine storage title");
        AssertTrue(DismantleUiText.LooksLikeStorageTabTitle("Drive Disc Storage [2003/3000]"), "drive disc storage title");
        AssertTrue(DismantleUiText.LooksLikeOtherStorageTitle("W-Engine Storage"), "w-engine storage is another tab");
        AssertTrue(DismantleUiText.LooksLikeOtherStorageTitle("W-Engine Storage [312/2000]"), "w-engine storage with count is another tab");
        AssertTrue(DismantleUiText.LooksLikeOtherStorageTitle("W-Engine Starage"), "w-engine storage OCR slip");
        AssertTrue(!DismantleUiText.LooksLikeOtherStorageTitle("Drive Disc Storage [2003/3000]"), "drive disc storage is the target tab");
        AssertTrue(!DismantleUiText.LooksLikeOtherStorageTitle("Drive Disc Storage"), "drive disc storage (no count) is the target tab");
        AssertTrue(!DismantleUiText.LooksLikeOtherStorageTitle("Dismantle Drive Discs 0/300"), "dismantle screen is not a storage tab");
        AssertTrue(!DismantleUiText.LooksLikeOtherStorageTitle("Quick Select"), "quick select is not a storage tab");
        AssertTrue(!DismantleUiText.LooksLikeOtherStorageTitle(""), "empty is not a storage tab");

        AssertTrue(DismantleUiText.LooksLikeDismantleScreenTitle("Dismantle Drive Discs 19/300", out var sel, out var cap) && sel == 19 && cap == 300, "dismantle title 19/300");
        AssertTrue(DismantleUiText.LooksLikeDismantleScreenTitle("Dismantle Drive Discs 0/300", out var sel0, out var cap0) && sel0 == 0 && cap0 == 300, "dismantle title 0/300");
        AssertTrue(!DismantleUiText.LooksLikeDismantleScreenTitle("Drive Disc Storage [2003/3000]", out _, out _), "warehouse title is not the dismantle screen");
        AssertTrue(!DismantleUiText.LooksLikeDismantleScreenTitle("Dismantle?", out _, out _), "prompt is not the dismantle screen");

        AssertTrue(DismantleUiText.LooksLikeQuickSelectButton("Quick Select"), "quick select label");
        AssertTrue(DismantleUiText.LooksLikeQuickSelectButton("auick Select("), "quick select OCR slip");
        AssertTrue(!DismantleUiText.LooksLikeQuickSelectButton("Deselect"), "deselect is not quick select");
        AssertTrue(!DismantleUiText.LooksLikeQuickSelectButton("Smart Discard"), "smart discard is not quick select");

        AssertTrue(DismantleUiText.LooksLikeDismantleButton("Dismantle"), "dismantle button");
        AssertTrue(DismantleUiText.LooksLikeDismantleButton("Disnantle"), "dismantle button OCR slip");
        AssertTrue(DismantleUiText.LooksLikeDismantleButton("Dismant"), "dismantle button cut OCR");
        AssertTrue(!DismantleUiText.LooksLikeDismantleButton("Quick Select"), "quick select is not dismantle");

        AssertTrue(DismantleUiText.LooksLikeQuickSelectDialogTitle("Quick Select"), "quick select dialog title");
        AssertTrue(!DismantleUiText.LooksLikeQuickSelectDialogTitle("Deselect"), "deselect is not the dialog title");
        AssertTrue(DismantleUiText.LooksLikeSelectAllDiscarded("Select all discarded"), "select all discarded label");
        AssertTrue(DismantleUiText.LooksLikeSelectAllDiscarded("select al icarded"), "select all discarded OCR slip");
        AssertTrue(DismantleUiText.LooksLikeSelectAllDiscarded("Select al discarded"), "select al discarded OCR slip");
        AssertTrue(DismantleUiText.LooksLikeSelectAllDiscarded("Select alldiscarded"), "select alldiscarded OCR slip");
        AssertTrue(DismantleUiText.LooksLikeSelectAllDiscarded("Select all iscarded"), "select all iscarded OCR slip");
        AssertTrue(!DismantleUiText.LooksLikeSelectAllDiscarded("elect l"), "truncated button text is not accepted");
        AssertTrue(!DismantleUiText.LooksLikeSelectAllDiscarded("Reset"), "reset is not select all discarded");
        AssertTrue(!DismantleUiText.LooksLikeSelectAllDiscarded("Drive Discs that meet the above conditions: 0"), "count line is not the button");
        AssertTrue(DismantleUiText.TryParseConditionCount("Drive Discs that meet the above conditions: 19", out var count19) && count19 == 19, "condition count 19");
        AssertTrue(DismantleUiText.TryParseConditionCount("Drive Discs that met the above conditions:0", out var count0) && count0 == 0, "condition count 0");
        AssertTrue(!DismantleUiText.TryParseConditionCount("random", out _), "noise is not a condition count");

        AssertTrue(DismantleUiText.LooksLikeConfirmPrompt("There are S-Rank Drive Discs among those selected.", "Dismantle?"), "S-rank confirm prompt");
        AssertTrue(!DismantleUiText.LooksLikeConfirmPrompt("ThereareRankDringhseted", ""), "unreadable prompt is rejected");
        AssertTrue(DismantleUiText.LooksLikeConfirmButton("Confirm"), "confirm button");
        AssertTrue(DismantleUiText.LooksLikeConfirmButton("confim"), "confirm OCR slip");
        AssertTrue(DismantleUiText.LooksLikeConfirmButton("confi"), "confirm short OCR slip");
        AssertTrue(!DismantleUiText.LooksLikeConfirmButton("Cancel"), "cancel is not confirm");
        AssertTrue(!DismantleUiText.LooksLikeConfirmButton("Reset"), "reset is not confirm");
        AssertTrue(DismantleUiText.LooksLikeObtainedTitle("Obtained"), "obtained title");
        AssertTrue(!DismantleUiText.LooksLikeObtainedTitle("Confirm"), "confirm is not obtained");

        var profile = ScanProfileFile.Load().ResolveRequired("dismantle-en-1920x1080");
        AssertTrue(profile.Dismantle is not null, "dismantle profile has dismantle layout");
        var layout = profile.Dismantle!;
        AssertEqual(4, layout.WarehouseDismantleButtonRect.Length, "warehouse dismantle button rect");
        AssertEqual(4, layout.CreationDismantleButtonRect.Length, "creation dismantle button rect");
        AssertEqual(4, layout.TitleRect.Length, "title rect");
        AssertEqual(4, layout.QuickSelectButtonRect.Length, "quick select button rect");
        AssertEqual(4, layout.DismantleButtonRect.Length, "dismantle button rect");
        AssertEqual(4, layout.QuickSelectTitleRect.Length, "quick select title rect");
        AssertEqual(4, layout.SelectAllDiscardedButtonRect.Length, "select all discarded rect");
        AssertEqual(4, layout.ConditionCountRect.Length, "condition count rect");
        AssertEqual(4, layout.QuickSelectConfirmButtonRect.Length, "quick select confirm rect");
        AssertEqual(4, layout.QuickSelectCloseRect.Length, "quick select close rect");
        AssertEqual(4, layout.ConfirmPromptLine1Rect.Length, "confirm prompt line 1 rect");
        AssertEqual(4, layout.ConfirmPromptLine2Rect.Length, "confirm prompt line 2 rect");
        AssertEqual(4, layout.PromptConfirmButtonRect.Length, "prompt confirm rect");
        AssertEqual(4, layout.ObtainedTitleRect.Length, "obtained title rect");
        AssertEqual(4, layout.ObtainedConfirmButtonRect.Length, "obtained confirm rect");
        AssertTrue(layout.SelectedBlueThreshold is > 0.05 and < 0.9, "selected blue threshold in sane range");

        // The Drive Disc tab point used to switch the storage tab lives in the warehouse profile.
        var warehouse = ScanProfileFile.Load().ResolveRequired("warehouse-en-1920x1080");
        AssertTrue(warehouse.Points.TryGetValue("driveDiscTab", out var tabPoint) && tabPoint.Length == 2, "warehouse profile has driveDiscTab point");
        AssertTrue(warehouse.Rectangles.ContainsKey("warehouseTitle"), "warehouse profile has warehouseTitle rect");
    }

    private static void TestDismantleValidation()
    {
        AssertEqual(0, JobValidation.ValidateDismantleDiscarded(new DismantleDiscardedRequest()).Count, "empty object is valid");
        AssertEqual(0, JobValidation.ValidateDismantleDiscarded(new DismantleDiscardedRequest { Id = "dismantle-1" }).Count, "optional id valid");
        AssertContains(string.Join(";", JobValidation.ValidateDismantleDiscarded(new DismantleDiscardedRequest { Id = new string('a', 129) })), "at most 128", "long id rejected");
        AssertContains(string.Join(";", JobValidation.ValidateDismantleDiscarded(null)), "JSON object", "null request rejected");
    }

    private sealed class FakeDismantleSource : IDismantleActionSource
    {
        public DismantleStepResult EnsureResult { get; set; } = DismantleStepResult.Success();
        public DismantleStepResult QuickSelectResult { get; set; } = DismantleStepResult.Success();
        public DismantleStepResult SelectAllResult { get; set; } = DismantleStepResult.Success();
        public DismantleStepResult QuickSelectConfirmResult { get; set; } = DismantleStepResult.Success();
        public DismantleStepResult DismantleClickResult { get; set; } = DismantleStepResult.Success();
        public DismantleStepResult PromptConfirmResult { get; set; } = DismantleStepResult.Success();
        public DismantleStepResult ObtainedConfirmResult { get; set; } = DismantleStepResult.Success();
        public bool CloseResult { get; set; } = true;
        public DismantleScreenKind Kind { get; set; } = DismantleScreenKind.DismantleScreen;
        public int SelectedCount { get; set; }
        public int DiscardedCount { get; set; } = 19;
        public bool PromptBeforeObtained { get; set; } = true;
        public int DropSelectAllClicks { get; set; }
        public bool DismantleDoesNothing { get; set; }
        public int EndSelectedCount { get; set; }
        public bool UnreadableSelectedCount { get; set; }
        public bool UnreadableCount { get; set; }
        public List<string> Calls { get; } = new();
        public int EnsureCalls { get; private set; }
        public int SelectAllClicks { get; private set; }
        public int PromptConfirmClicks { get; private set; }
        public int ObtainedConfirmClicks { get; private set; }
        public int CloseCalls { get; private set; }
        public bool SelectAllSelected { get; private set; }
        public int Count { get; private set; }

        public Task<DismantleScreenKind> DetectScreenAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(Kind);
        }

        public Task<DismantleStepResult> EnsureDismantleScreenAsync(CancellationToken cancellationToken)
        {
            Calls.Add("ensure");
            EnsureCalls++;
            if (EnsureResult.Ok)
            {
                Kind = DismantleScreenKind.DismantleScreen;
            }

            return Task.FromResult(EnsureResult);
        }

        public Task<DismantleScreenSnapshot?> ReadDismantleScreenAsync(CancellationToken cancellationToken)
        {
            if (Kind != DismantleScreenKind.DismantleScreen)
            {
                return Task.FromResult<DismantleScreenSnapshot?>(null);
            }

            var selected = UnreadableSelectedCount ? (int?)null : SelectedCount;
            var title = $"Dismantle Drive Discs {SelectedCount}/300";
            return Task.FromResult<DismantleScreenSnapshot?>(new DismantleScreenSnapshot(title, selected, 300, "Quick Select", "Dismantle"));
        }

        public Task<QuickSelectSnapshot?> ReadQuickSelectAsync(CancellationToken cancellationToken)
        {
            if (Kind != DismantleScreenKind.QuickSelectDialog)
            {
                return Task.FromResult<QuickSelectSnapshot?>(null);
            }

            var count = UnreadableCount ? (int?)null : Count;
            var countText = UnreadableCount ? "Drive Discs that meet the above conditions:" : $"Drive Discs that meet the above conditions: {Count}";
            return Task.FromResult<QuickSelectSnapshot?>(new QuickSelectSnapshot("Quick Select", "Select all discarded", countText, count, SelectAllSelected));
        }

        public Task<DismantleStepResult> ClickQuickSelectAsync(CancellationToken cancellationToken)
        {
            Calls.Add("quickselect");
            if (QuickSelectResult.Ok)
            {
                Kind = DismantleScreenKind.QuickSelectDialog;
                SelectAllSelected = false;
                Count = 0;
            }

            return Task.FromResult(QuickSelectResult);
        }

        public Task<DismantleStepResult> ClickSelectAllDiscardedAsync(CancellationToken cancellationToken)
        {
            Calls.Add("selectall");
            SelectAllClicks++;
            if (!SelectAllResult.Ok)
            {
                return Task.FromResult(SelectAllResult);
            }

            if (DropSelectAllClicks > 0)
            {
                DropSelectAllClicks--;
                return Task.FromResult(DismantleStepResult.Success());
            }

            SelectAllSelected = true;
            Count = DiscardedCount;
            return Task.FromResult(DismantleStepResult.Success());
        }

        public Task<DismantleStepResult> ClickQuickSelectConfirmAsync(CancellationToken cancellationToken)
        {
            Calls.Add("quickselectconfirm");
            if (QuickSelectConfirmResult.Ok)
            {
                Kind = DismantleScreenKind.DismantleScreen;
                SelectedCount = Count;
                SelectAllSelected = false;
            }

            return Task.FromResult(QuickSelectConfirmResult);
        }

        public Task<bool> CloseQuickSelectAsync(CancellationToken cancellationToken)
        {
            Calls.Add("closequickselect");
            CloseCalls++;
            if (CloseResult)
            {
                Kind = DismantleScreenKind.DismantleScreen;
                SelectAllSelected = false;
            }

            return Task.FromResult(CloseResult);
        }

        public Task<DismantleStepResult> ClickDismantleAsync(CancellationToken cancellationToken)
        {
            Calls.Add("dismantle");
            if (DismantleClickResult.Ok && !DismantleDoesNothing)
            {
                Kind = PromptBeforeObtained ? DismantleScreenKind.ConfirmPrompt : DismantleScreenKind.ObtainedDialog;
            }

            return Task.FromResult(DismantleClickResult);
        }

        public Task<DismantleStepResult> ClickPromptConfirmAsync(CancellationToken cancellationToken)
        {
            Calls.Add("promptconfirm");
            PromptConfirmClicks++;
            if (PromptConfirmResult.Ok)
            {
                Kind = DismantleScreenKind.ObtainedDialog;
            }

            return Task.FromResult(PromptConfirmResult);
        }

        public Task<DismantleStepResult> ClickObtainedConfirmAsync(CancellationToken cancellationToken)
        {
            Calls.Add("obtainedconfirm");
            ObtainedConfirmClicks++;
            if (ObtainedConfirmResult.Ok)
            {
                Kind = DismantleScreenKind.DismantleScreen;
                SelectedCount = EndSelectedCount;
            }

            return Task.FromResult(ObtainedConfirmResult);
        }
    }

    private static async Task TestDismantleExecutor()
    {
        DiscDismantleExecutor MakeExecutor(FakeDismantleSource source)
        {
            return new DiscDismantleExecutor(source, (_, _) => Task.CompletedTask)
            {
                PollIntervalMs = 1,
                ScreenTimeoutMs = 30,
                DialogTimeoutMs = 30,
                SelectTimeoutMs = 12,
                DismantleTimeoutMs = 25,
                ObtainedTimeoutMs = 25,
            };
        }

        async Task<InstructionExecutionResult> Run(
            DiscDismantleExecutor executor,
            JobInstruction instruction,
            bool dryRun = false)
        {
            return await executor.ExecuteAsync(
                instruction,
                new InstructionExecutionContext("job-dismantle", 0, 1, dryRun),
                CancellationToken.None).ConfigureAwait(false);
        }

        JobInstruction Instruction() => new(
            "dismantle-discarded",
            JobAction.DismantleDiscarded,
            new DiscDto { Id = "dismantle-discarded" },
            string.Empty);

        // 1. Happy path: 19 discarded discs with the S-Rank confirmation prompt.
        var happy = new FakeDismantleSource { DiscardedCount = 19 };
        using (var executor = MakeExecutor(happy))
        {
            var result = await Run(executor, Instruction());
            AssertEqual(InstructionOutcome.Success, result.Outcome, "dismantle happy path");
            AssertEqual("ensure,quickselect,selectall,quickselectconfirm,dismantle,promptconfirm,obtainedconfirm", string.Join(",", happy.Calls), "dismantle call order");
            AssertEqual(0, happy.SelectedCount, "dismantle screen ends with 0 selected");
            AssertEqual(1, happy.PromptConfirmClicks, "S-rank prompt confirmed once");
            AssertEqual(1, happy.ObtainedConfirmClicks, "Obtained confirmed once");
            AssertContains(result.Message ?? "", "Dismantled 19", "dismantle success message");
        }

        // 2. No S-Rank discs: Dismantle goes straight to the Obtained screen.
        var noPrompt = new FakeDismantleSource { DiscardedCount = 4, PromptBeforeObtained = false };
        using (var executor = MakeExecutor(noPrompt))
        {
            var result = await Run(executor, Instruction());
            AssertEqual(InstructionOutcome.Success, result.Outcome, "dismantle without prompt");
            AssertEqual(0, noPrompt.PromptConfirmClicks, "no prompt confirm click");
            AssertEqual("ensure,quickselect,selectall,quickselectconfirm,dismantle,obtainedconfirm", string.Join(",", noPrompt.Calls), "dismantle without prompt call order");
        }

        // 3. Zero discarded discs: already_correct, dialog closed, nothing dismantled.
        var zero = new FakeDismantleSource { DiscardedCount = 0 };
        using (var executor = MakeExecutor(zero))
        {
            var result = await Run(executor, Instruction());
            AssertEqual(InstructionOutcome.AlreadyCorrect, result.Outcome, "zero discarded is already_correct");
            AssertEqual(1, zero.CloseCalls, "Quick Select dialog closed");
            AssertContains(string.Join(",", zero.Calls), "closequickselect", "dialog close called");
            AssertTrue(!zero.Calls.Contains("quickselectconfirm") && !zero.Calls.Contains("dismantle"), "no Dismantle click when nothing is discarded");
            AssertContains(result.Message ?? "", "nothing was dismantled", "zero discarded message");
        }

        // 4. A dropped Select all discarded click is retried once.
        var dropped = new FakeDismantleSource { DiscardedCount = 7, DropSelectAllClicks = 1 };
        using (var executor = MakeExecutor(dropped))
        {
            var result = await Run(executor, Instruction());
            AssertEqual(InstructionOutcome.Success, result.Outcome, "dropped select-all click retried");
            AssertEqual(2, dropped.SelectAllClicks, "two Select all discarded clicks");
        }

        // 5. Select all discarded click never verifies: ui_error and the dialog is closed.
        var never = new FakeDismantleSource { DiscardedCount = 6, DropSelectAllClicks = 99 };
        using (var executor = MakeExecutor(never))
        {
            var result = await Run(executor, Instruction());
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "unverified select-all is ui_error");
            AssertEqual(2, never.SelectAllClicks, "Select all discarded clicked twice");
            AssertEqual(1, never.CloseCalls, "dialog closed after failure");
            AssertContains(result.Message ?? "", "could not be verified", "unverified select-all message");
            AssertTrue(!never.Calls.Contains("dismantle"), "no Dismantle click after unverified select-all");
        }

        // 6. Discs already selected before starting: fail closed without input.
        var preselected = new FakeDismantleSource { SelectedCount = 5 };
        using (var executor = MakeExecutor(preselected))
        {
            var result = await Run(executor, Instruction());
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "preselected discs is ui_error");
            AssertEqual("ensure", string.Join(",", preselected.Calls), "no clicks with preselected discs");
            AssertContains(result.Message ?? "", "already shows 5", "preselected message");
        }

        // 7. Unreadable selected count on the Dismantle Drive Discs title: ocr_error, no clicks.
        var unreadableTitle = new FakeDismantleSource { UnreadableSelectedCount = true };
        using (var executor = MakeExecutor(unreadableTitle))
        {
            var result = await Run(executor, Instruction());
            AssertEqual(InstructionOutcome.OcrError, result.Outcome, "unreadable selected count is ocr_error");
            AssertEqual("ensure", string.Join(",", unreadableTitle.Calls), "no clicks with unreadable title count");
        }

        // 8. Select all highlighted but the Quick Select count cannot be read: ocr_error, no Confirm click.
        var unreadableCount = new FakeDismantleSource { DiscardedCount = 3, UnreadableCount = true };
        using (var executor = MakeExecutor(unreadableCount))
        {
            var result = await Run(executor, Instruction());
            AssertEqual(InstructionOutcome.OcrError, result.Outcome, "unreadable Quick Select count is ocr_error");
            AssertTrue(!unreadableCount.Calls.Contains("quickselectconfirm"), "no Confirm click with unreadable count");
        }

        // 9. Dismantle button label missing: ui_error before any click.
        var noButton = new FakeDismantleSource { DismantleClickResult = DismantleStepResult.UiError("Dismantle button was not found on the Dismantle Drive Discs screen (OCR 'x').") };
        using (var executor = MakeExecutor(noButton))
        {
            var result = await Run(executor, Instruction());
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "missing Dismantle button is ui_error");
            AssertEqual(0, noButton.PromptConfirmClicks, "no prompt confirm click");
            AssertEqual(0, noButton.ObtainedConfirmClicks, "no Obtained confirm click");
        }

        // 10. Dismantle does nothing (screen stays on the list): ui_error.
        var stuck = new FakeDismantleSource { DismantleDoesNothing = true };
        using (var executor = MakeExecutor(stuck))
        {
            var result = await Run(executor, Instruction());
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "Dismantle with no screen change is ui_error");
            AssertContains(result.Message ?? "", "did not reach the Obtained screen", "stuck dismantle message");
            AssertEqual(0, stuck.ObtainedConfirmClicks, "no Obtained confirm click");
        }

        // 11. Prompt Confirm fails: ui_error, no Obtained confirm click.
        var promptFail = new FakeDismantleSource { PromptConfirmResult = DismantleStepResult.UiError("Confirm button was not found on the dismantle confirmation prompt (OCR 'x').") };
        using (var executor = MakeExecutor(promptFail))
        {
            var result = await Run(executor, Instruction());
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "prompt confirm failure is ui_error");
            AssertEqual(0, promptFail.ObtainedConfirmClicks, "no Obtained confirm click after prompt failure");
        }

        // 12. Obtained Confirm fails: ui_error.
        var obtainedFail = new FakeDismantleSource { ObtainedConfirmResult = DismantleStepResult.UiError("Obtained screen was not found (OCR 'x').") };
        using (var executor = MakeExecutor(obtainedFail))
        {
            var result = await Run(executor, Instruction());
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "Obtained confirm failure is ui_error");
        }

        // 13. Final screen still shows selected discs: ui_error.
        var leftover = new FakeDismantleSource { EndSelectedCount = 2 };
        using (var executor = MakeExecutor(leftover))
        {
            var result = await Run(executor, Instruction());
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "leftover selection is ui_error");
            AssertContains(result.Message ?? "", "still shows 2", "leftover message");
        }

        // 14. Ensure failure: ui_error, no further input.
        var ensureFail = new FakeDismantleSource { EnsureResult = DismantleStepResult.UiError("current screen was not recognized") };
        using (var executor = MakeExecutor(ensureFail))
        {
            var result = await Run(executor, Instruction());
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "ensure failure is ui_error");
            AssertEqual("ensure", string.Join(",", ensureFail.Calls), "no clicks after ensure failure");
        }

        // 15. Dry run sends no game input and reports the plan.
        var dry = new FakeDismantleSource();
        using (var executor = MakeExecutor(dry))
        {
            var result = await Run(executor, Instruction(), dryRun: true);
            AssertEqual(InstructionOutcome.Success, result.Outcome, "dry run reports the plan");
            AssertEqual(0, dry.EnsureCalls, "dry run does not open the screen");
            AssertEqual(0, dry.Calls.Count, "dry run makes no source calls");
            AssertContains(result.Message ?? "", "dry-run", "dry run message");
        }

        // 16. Wrong action fails closed without input.
        var wrong = new FakeDismantleSource();
        using (var executor = MakeExecutor(wrong))
        {
            var result = await Run(executor, new JobInstruction("d", JobAction.Dismantle, new DiscDto { Id = "d" }, string.Empty));
            AssertEqual(InstructionOutcome.UiError, result.Outcome, "wrong action is ui_error");
            AssertEqual(0, wrong.Calls.Count, "wrong action makes no source calls");
        }

        // 17. Composite executor routes DismantleDiscarded to the dismantle executor.
        var warehouseStub = new StubInstructionExecutor();
        var equipmentStub = new StubInstructionExecutor();
        var tuneStub = new StubInstructionExecutor();
        var upgradeStub = new StubInstructionExecutor();
        var dismantleStub = new StubInstructionExecutor();
        var composite = new ManagerInstructionExecutor(warehouseStub, equipmentStub, tuneStub, upgradeStub, dismantleStub);
        await composite.ExecuteAsync(
            Instruction(),
            new InstructionExecutionContext("job-c", 0, 1, false),
            CancellationToken.None).ConfigureAwait(false);
        AssertEqual(1, dismantleStub.Calls, "DismantleDiscarded routed to the dismantle executor");
        AssertEqual(0, upgradeStub.Calls, "DismantleDiscarded not routed to the upgrade executor");
        AssertEqual(0, tuneStub.Calls, "DismantleDiscarded not routed to the tune executor");
        AssertEqual(0, equipmentStub.Calls, "DismantleDiscarded not routed to the equip executor");
        AssertEqual(0, warehouseStub.Calls, "DismantleDiscarded not routed to the warehouse executor");
    }

    private static async Task TestDismantleServer()
    {
        var instructions = new List<JobInstruction>();
        using var host = TestHost.Start((instruction, context, ct) =>
        {
            lock (instructions)
            {
                instructions.Add(instruction);
            }

            return Task.FromResult(InstructionExecutionResult.Success());
        });

        var post = await SendAsync(host.Http, HttpMethod.Post, "/dismantle-discarded", "{}");
        AssertEqual(202, post.Status, $"dismantle-discarded accepted ({post.Body})");
        using var accepted = JsonDocument.Parse(post.Body);
        AssertEqual(1, accepted.RootElement.GetProperty("total").GetInt32(), "dismantle-discarded total");
        await WaitForCompletedAsync(host.Http, accepted.RootElement.GetProperty("jobId").GetString()!);
        AssertEqual(1, instructions.Count, "dismantle-discarded instruction count");
        AssertEqual(JobAction.DismantleDiscarded, instructions[0].Action, "dismantle-discarded action");
        AssertEqual("dismantle-discarded", instructions[0].Id, "default instruction id");

        var custom = await SendAsync(host.Http, HttpMethod.Post, "/dismantle-discarded", JsonSerializer.Serialize(new DismantleDiscardedRequest { Id = "custom-id" }));
        AssertEqual(202, custom.Status, "dismantle-discarded with id accepted");
        using var customAccepted = JsonDocument.Parse(custom.Body);
        await WaitForCompletedAsync(host.Http, customAccepted.RootElement.GetProperty("jobId").GetString()!);
        AssertEqual("custom-id", instructions[1].Id, "custom instruction id echoed");

        var longId = await SendAsync(host.Http, HttpMethod.Post, "/dismantle-discarded", JsonSerializer.Serialize(new DismantleDiscardedRequest { Id = new string('a', 129) }));
        AssertEqual(400, longId.Status, "long id 400");
        AssertContains(longId.Body, "at most 128", "long id message");

        var emptyBody = await SendAsync(host.Http, HttpMethod.Post, "/dismantle-discarded", "");
        AssertEqual(400, emptyBody.Status, "empty body 400");

        var get = await SendAsync(host.Http, HttpMethod.Get, "/dismantle-discarded");
        AssertEqual(405, get.Status, "GET /dismantle-discarded 405");
    }

    private static async Task TestPlaceholderExecutor()
    {
        var settings = new ManagerSettings { Port = 0 };
        var engine = new JobEngine(new PlaceholderInstructionExecutor(), GameCatalogs.LoadDefault(), settings);
        try
        {
            var accepted = engine.AcceptLock(new LockRequest { Lock = new() { MakeDisc("d1") } });
            AssertTrue(accepted.Accepted && accepted.Job is not null, "placeholder job accepted");
            var deadline = Environment.TickCount64 + 5000;
            while (Environment.TickCount64 < deadline && engine.GetStatus().State != "completed")
            {
                await Task.Delay(10);
            }

            var status = engine.GetStatus();
            AssertEqual("completed", status.State, "placeholder job completed");
            var result = engine.GetResult(accepted.Job!.JobId);
            AssertTrue(result is not null, "placeholder result stored");
            AssertEqual(InstructionStatus.UiError, result!.Results[0].Status, "placeholder fails closed with ui_error");
            AssertContains(result.Results[0].Message ?? "", "not implemented", "placeholder message");
            AssertEqual(1, result.Summary.Errors, "placeholder summary errors");
        }
        finally
        {
            engine.Dispose();
        }
    }
}
