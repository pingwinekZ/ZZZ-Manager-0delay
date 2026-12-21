using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ZZZManager.Core;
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
        Run("matcher: duplicate tie-breaking", TestDuplicateTieBreaking);
        Run("json: wire shapes and snake_case statuses", TestWireJson);
        Run("settings: origin policy", TestOriginPolicy);

        await RunAsync("server: health, CORS, preflight, idle status", TestServerBasics);
        await RunAsync("server: lock job lifecycle and result summary", TestLockJobLifecycle);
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
        IEnumerable<(string Name, string Value)>? headers = null)
    {
        using var request = new HttpRequestMessage(method, path);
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
        AssertTrue(!settings.IsOriginAllowed("https://evil.example"), "public origin denied by default");
        AssertTrue(!settings.IsOriginAllowed("null"), "null origin denied");
        AssertTrue(!settings.IsOriginAllowed(""), "empty origin denied");
        AssertTrue(!settings.IsOriginAllowed("ftp://localhost"), "non-http scheme denied");
        AssertTrue(!settings.IsOriginAllowed("http://localhost.evil.example"), "lookalike host denied");

        AssertEqual("https://play.example.com", ManagerSettings.NormalizeOrigin("https://Play.Example.com/"), "normalize origin");
        AssertEqual("https://example.com", ManagerSettings.NormalizeOrigin("https://example.com:443/path"), "default port stripped");
        settings.AllowedOrigins = new List<string> { "https://play.example.com/", "not a url" };
        settings.Normalize();
        AssertEqual(1, settings.AllowedOrigins.Count, "invalid configured origin dropped");
        AssertTrue(settings.IsOriginAllowed("https://play.example.com"), "configured origin allowed");
        AssertTrue(!settings.IsOriginAllowed("http://play.example.com"), "different scheme denied");
        AssertTrue(!settings.IsOriginAllowed("https://play.example.com:8443"), "different port denied");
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
            Func<bool>? gameAlive)
        {
            Settings = settings;
            Engine = new JobEngine(executor, GameCatalogs.LoadDefault(), settings);
            Server = new ManagerServer(Engine, settings, gameAlive ?? (() => true));
            Http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(10),
            };
        }

        public static TestHost Start(
            Func<JobInstruction, InstructionExecutionContext, CancellationToken, Task<InstructionExecutionResult>> handler,
            Func<bool>? gameAlive = null,
            Action<ManagerSettings>? configure = null)
        {
            var settings = new ManagerSettings { Port = 0 };
            configure?.Invoke(settings);
            var host = new TestHost(settings, new DelegateExecutor(handler), gameAlive);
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
