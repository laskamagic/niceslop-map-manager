using System.IO.Compression;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using NiceSlop.Core;
using NiceSlop.EmojiRender;
using NiceSlop.UI;
using SteamDatabase.ValvePak;
using CoreLib = NiceSlop.Core.Core;

namespace SmokeTests;

/// <summary>Небольшой автономный набор проверок ядра нового приложения.</summary>
internal static class Program
{
    private static int _failed;
    private static int _passed;
    private static string _scratch = "";

    private static void Check(bool condition, string name)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine("PASS " + name);
        }
        else
        {
            _failed++;
            Console.WriteLine("FAIL " + name);
        }
    }

    private static void Equal<T>(T actual, T expected, string name)
    {
        bool ok = EqualityComparer<T>.Default.Equals(actual, expected);
        if (!ok)
        {
            Console.WriteLine($"  expected: {expected}; actual: {actual}");
        }
        Check(ok, name);
    }

    private static void Throws<T>(Action action, string name) where T : Exception
    {
        try
        {
            action();
            Check(false, name + " (no exception)");
        }
        catch (T)
        {
            Check(true, name);
        }
        catch (Exception error)
        {
            Console.WriteLine($"  wrong exception {error.GetType().Name}: {error.Message}");
            Check(false, name);
        }
    }

    [STAThread]
    private static int Main()
    {
        _scratch = Path.Combine(FindWorkspaceRoot(), "_work", "smoke-" + Guid.NewGuid().ToString("N"));
        string tempRoot = Path.Combine(_scratch, "main");
        Directory.CreateDirectory(tempRoot);
        try
        {
            TestConfig();
            TestGroups();
            TestCatalog();
            TestCoreHelpers();
            TestLocalGamesAndInfo();
            TestManualSteamLibrarySearch(tempRoot);
            TestWebTestSites();
            TestStrictGameDetection(tempRoot);
            TestMapFileHelpers();
            TestScanCacheAndErrors(tempRoot);
            TestSource1ArchiveInstall(tempRoot);
            TestTextWrapping();
            TestEmojiRendering();
            TestVpk();
            TestLocalMedia();
            TestMapPlan(tempRoot);
            TestZip();
            TestStorageAndLanguages(tempRoot);
            TestDisplayAndInputRules();
            TestWorkshopMetadataIsolation();
            TestLegacyStorageMigration(tempRoot);
            TestQueue();
            TestLaunch();
            TestLogBook(tempRoot);
            TestTypographyAndQueueText();
            TestLocalizationAndTheme();
            TestQueueDeferredCancel();
            TestSourceCatalogs(tempRoot);
            TestV116Fixes();
            TestDarkReaderNewlines();
            TestRender();
            TestMapViewInteractions();
            TestScrollWidgets();
        }
        catch (Exception error)
        {
            Console.WriteLine("UNHANDLED " + error);
            _failed++;
        }
        finally
        {
            try
            {
                if (_scratch.Length > 0)
                {
                    Directory.Delete(_scratch, true);
                }
            }
            catch
            {
                // Временные файлы тестов не влияют на результат проверки.
            }
        }
        Console.WriteLine($"RESULT passed={_passed} failed={_failed}");
        return _failed == 0 ? 0 : 1;
    }

    /// <summary>Находит корень рабочей папки, поднимаясь от каталога сборки тестов.</summary>
    private static string FindWorkspaceRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "NiceSlop")) &&
                Directory.Exists(Path.Combine(directory.FullName, "tests")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        return Environment.CurrentDirectory;
    }

    private static void TestConfig()
    {
        var cfg = AppConfig.FromJson(JsonNode.Parse(
            "{\"lang\":\"EN\",\"view_mode\":\"grid\",\"size_match_percent\":1.5,\"size_match_min_bytes\":0," +
            "\"custom_groups\":[{\"id\":\"g1\",\"name\":\"Fav\",\"maps\":[\"123456\"]}],\"window_positions\":{\"help\":[10,20],\"bad\":[1,2]}}"));
        Equal(cfg.Language, "en", "config alias lang + lowercase");
        Equal(cfg.ViewMode, "grid", "config view mode");
        Equal(cfg.SizeMatchPercent, 1.5, "config double");
        Equal(cfg.SizeMatchMinBytes, 0L, "config long");
        var localCfg = AppConfig.FromJson(JsonNode.Parse(
            "{\"custom_map_folder\":\"C:\\\\local-maps\",\"search_paths\":[\"e:/SteamLibrary/steamapps\",\"E:\\\\SteamLibrary\\\\steamapps\\\\\"],\"mode_filter\":\"SURF\"}"));
        Equal(localCfg.CustomMapFolder, "C:\\local-maps", "config custom map folder");
        Equal(localCfg.ModeFilter, "SURF", "config accepts surf mode filter");
        Equal(AppConfig.Normalize(localCfg).CustomMapFolder, "C:\\local-maps", "config keeps custom folder");
        Check(localCfg.SearchPaths.SequenceEqual(new[] { @"E:\SteamLibrary\steamapps", @"C:\local-maps" }),
            "config search paths canonicalized and deduplicated");
        Check(localCfg.SearchPaths.Contains(@"C:\local-maps"), "config migrates old custom folder to search paths");
        Check(cfg.CustomGroups.Count == 1 && cfg.CustomGroups[0].Name == "Fav", "config groups");
        Check(cfg.WindowPositions.ContainsKey("help") && !cfg.WindowPositions.ContainsKey("bad"), "config window positions");
        var excludedCfg = AppConfig.FromJson(JsonNode.Parse(
            "{\"excluded_search_paths\":[\"e:/SteamLibrary/steamapps/\",\"E:\\\\SteamLibrary\\\\steamapps\"]}"));
        Check(excludedCfg.ExcludedSearchPaths.SequenceEqual(new[] { @"E:\SteamLibrary\steamapps" }) &&
              AppConfig.Normalize(excludedCfg).ExcludedSearchPaths.SequenceEqual(excludedCfg.ExcludedSearchPaths),
            "config excluded search paths are canonicalized, deduplicated and survive normalization");
        Check(CoreLib.IsPathExcluded(@"e:\steamlibrary\steamapps\common\Counter-Strike Global Offensive\game\csgo\maps",
                  excludedCfg.ExcludedSearchPaths) &&
              CoreLib.IsPathExcluded(@"E:\SteamLibrary\steamapps", excludedCfg.ExcludedSearchPaths) &&
              !CoreLib.IsPathExcluded(@"E:\SteamLibrary\steamapps2", excludedCfg.ExcludedSearchPaths) &&
              !CoreLib.IsPathExcluded(@"E:\SteamLibrary\steamapps\common\x", new[] { @"E:\SteamLibrary\steamapps\common\x2" }),
            "folder removal: excluded root and everything inside it match, sibling names do not");
        var withSizes = AppConfig.FromJson(JsonNode.Parse(
            "{\"window_positions\":{\"main\":[10,20,800,600,1],\"settings\":[30,40,760,700],\"queue\":[5,6],\"bad\":[1,2,3,4]}}"));
        Check(withSizes.WindowPositions["main"].SequenceEqual(new[] { 10, 20, 800, 600, 1 }), "config main window rect + maximized");
        Check(withSizes.WindowPositions["settings"].SequenceEqual(new[] { 30, 40, 760, 700 }), "config saved window size");
        Check(withSizes.WindowPositions["queue"].SequenceEqual(new[] { 5, 6 }), "config old window position pair");
        Check(!withSizes.WindowPositions.ContainsKey("bad"), "config bad window size ignored");
        Equal(AppInfo.AppName, "NiceSlop: map manager", "app display name");
        Equal(AppInfo.DataFolderName, "NiceSlop", "app data folder name");
        Equal(AppInfo.HomeEnvVar, "NICESLOP_HOME", "app home env var");
        Check(Storage.DocumentNames.SequenceEqual(new[] { "readme.md", "credits.md", "license" }), "document file names lowercase");
        var doc = cfg.ToDocument("ru");
        Equal(doc["general"]?["language"]?.GetValue<string>(), "en", "config document general.language");
        Check(doc["about"]?.GetValue<string>()?.Contains("NiceSlop: map manager") == true, "config document about brand");
        var flat = AppConfig.FromJson(JsonNode.Parse("{\"workshop_path\":\"C:\\\\maps\",\"allow_foreign\":false}"));
        Check(flat.WorkshopPath == "C:\\maps" && !flat.AllowSteamApi, "config flat legacy");
        // Объединение режимов: старые значения фильтра мигрируют без потери выбора.
        Equal(AppConfig.FromJson(JsonNode.Parse("{\"mode_filter\":\"KZ\"}")).ModeFilter, "KZ_BHOP", "config legacy KZ filter migrated");
        Equal(AppConfig.FromJson(JsonNode.Parse("{\"mode_filter\":\"BHOP\"}")).ModeFilter, "KZ_BHOP", "config legacy BHOP filter migrated");
        Equal(AppConfig.FromJson(JsonNode.Parse("{\"mode_filter\":\"MG\"}")).ModeFilter, "MG_COOP", "config legacy MG filter migrated");
        Equal(AppConfig.FromJson(JsonNode.Parse("{\"mode_filter\":\"COOP\"}")).ModeFilter, "MG_COOP", "config legacy COOP filter migrated");
        Equal(AppConfig.FromJson(JsonNode.Parse("{\"mode_filter\":\"KZ_BHOP\"}")).ModeFilter, "KZ_BHOP", "config new KZ_BHOP filter kept");
        Equal(AppConfig.FromJson(JsonNode.Parse("{\"mode_filter\":\"MG_COOP\"}")).ModeFilter, "MG_COOP", "config new MG_COOP filter kept");
        Equal(AppConfig.FromJson(JsonNode.Parse("{\"mode_filter\":\"BOGUS\"}")).ModeFilter, "ALL", "config unknown filter falls back to ALL");
        Equal(AppConfig.FromJson(JsonNode.Parse("{\"general\":{\"mode_filter\":\"SURF\"}}")).ModeFilter, "SURF", "config section filter kept");
        Equal(AppConfig.FromJson(JsonNode.Parse("{\"theme\":\"light\"}")).Theme, "light", "config light theme kept");
        Equal(AppConfig.FromJson(JsonNode.Parse("{\"general\":{\"theme\":\"newyear\"}}")).Theme, "newyear",
            "config section newyear theme kept");
        Equal(AppConfig.FromJson(JsonNode.Parse("{\"theme\":\"bogus\"}")).Theme, "dark", "config unknown theme falls back to dark");
    }

    private static void TestGroups()
    {
        var groups = new List<GroupModel>();
        var group = Groups.Create(groups, "  Escape  ");
        Equal(group.Name, "Escape", "group create trims");
        Check(groups.Count == 1 && group.Id.StartsWith("g"), "group create id");
        try
        {
            Groups.Create(groups, "escape");
            Check(false, "group duplicate rejected");
        }
        catch (GroupError error)
        {
            Equal(error.Code, Groups.ErrorDuplicate, "group duplicate code");
        }
        Throws<GroupError>(() => Groups.Create(groups, "   "), "group empty rejected");
        Throws<GroupError>(() => Groups.Create(groups, new string('x', 21)), "group too long rejected");
        Groups.SetMapGroups(groups, "3070290043", new[] { group.Id });
        Check(groups[0].Maps.SequenceEqual(new[] { "3070290043" }), "group map add");
        Check(Groups.GroupsForMap(groups, "3070290043").SequenceEqual(new[] { group.Id }), "groups for map");
        Groups.Rename(groups, group.Id, "Escape maps");
        Equal(groups[0].Name, "Escape maps", "group rename");
        Groups.SetMapGroups(groups, "3070290043", Array.Empty<string>());
        Check(groups[0].Maps.Count == 0, "group map remove");
        Check(Groups.Delete(groups, group.Id) is not null && groups.Count == 0, "group delete");
        var normalized = Groups.Normalize(JsonNode.Parse(
            "[{\"id\":\"a\",\"name\":\"A\",\"maps\":[\"1\",\"1\",\" \",3]},{\"id\":\"a\",\"name\":\"B\"},{\"id\":\"\",\"name\":\"C\"},5]"));
        Check(normalized.Count == 1 && normalized[0].Maps.SequenceEqual(new[] { "1" }), "group normalize");
        var many = new List<GroupModel>();
        for (int index = 0; index < Groups.MaxGroups; index++)
        {
            Groups.Create(many, $"Группа {index + 1}");
        }
        Equal(many.Count, 10, "group limit allows ten groups");
        try
        {
            Groups.Create(many, "Одиннадцатая");
            Check(false, "group limit rejects eleventh");
        }
        catch (GroupError error)
        {
            Equal(error.Code, Groups.ErrorLimit, "group limit error code");
        }
        var tooMany = new JsonArray();
        for (int index = 0; index < 12; index++)
        {
            tooMany.Add(new JsonObject { ["id"] = $"g{index}", ["name"] = $"G{index}", ["maps"] = new JsonArray() });
        }
        Equal(Groups.Normalize(tooMany).Count, 10, "group normalize truncates to ten");
        Equal(Groups.Normalize(JsonNode.Parse("[{\"id\":\"x\",\"name\":\"abcdefghijklmnopqrstuvwxyz\"}]"))[0].Name,
            "abcdefghijklmnopqrst", "group normalize truncates name to twenty");
        // Эмодзи: одна графема считается одним символом, включая семейные ZWJ-последовательности.
        const string family = "👨‍👩‍👧‍👦";
        Equal(Groups.DisplayLength(family), 1, "emoji: ZWJ family is one visible character");
        Equal(Groups.DisplayLength("🔥"), 1, "emoji: surrogate pair is one visible character");
        var emojiGroups = new List<GroupModel>();
        var emojiGroup = Groups.Create(emojiGroups, "🔥 ZE 🚀 " + family);
        Equal(emojiGroup.Name, "🔥 ZE 🚀 " + family, "emoji: group name accepted unchanged");
        string emojiPath = Path.Combine(_scratch, "emoji-groups.json");
        Check(Storage.WriteJson(emojiPath, emojiGroups), "emoji: group written to UTF-8 JSON");
        var emojiJson = File.ReadAllText(emojiPath, Encoding.UTF8);
        var emojiRestored = Groups.Normalize(JsonNode.Parse(emojiJson));
        Check(emojiRestored.Count == 1 && emojiRestored[0].Name == emojiGroup.Name,
            "emoji: UTF-8 JSON round trip stores group without corruption");
        string twentyEmoji = string.Concat(Enumerable.Repeat("😀", Groups.MaxNameLength));
        Groups.Rename(emojiGroups, emojiGroup.Id, twentyEmoji);
        Equal(Groups.DisplayLength(emojiGroups[0].Name), 20, "emoji: twenty emoji fit the limit");
        try
        {
            Groups.Create(emojiGroups, twentyEmoji + "😀");
            Check(false, "emoji: twenty-one emoji rejected");
        }
        catch (GroupError error)
        {
            Equal(error.Code, Groups.ErrorTooLong, "emoji: over-limit error is too_long");
        }
    }

    private static void TestCatalog()
    {
        var json = Catalog.ParseWebCatalog(
            "{\"maps\":[{\"id\":\"3070290043\",\"url\":\"https://example.org/maps/3070290043.zip\",\"size\":123456," +
            "\"modified\":\"2026-01-01T12:00:00Z\",\"title\":\"ZE Test\",\"map_name\":\"ze_test\",\"author\":\"A\",\"mode\":\"ze\"}]}",
            "https://example.org/list.json");
        Check(json.TryGetValue("3070290043", out var entry), "catalog JSON map parsed");
        if (entry is not null)
        {
            Equal(entry.Source, "web", "catalog source");
            Equal(entry.Mode, "ZE", "catalog mode uppercased");
            Equal(entry.Title, "ZE Test", "catalog title");
            Equal(entry.Size, 123456L, "catalog size");
            Equal(entry.Modified, 1767268800L, "catalog ISO timestamp");
            Equal(entry.Url, "https://example.org/maps/3070290043.zip", "catalog url");
        }
        var text = Catalog.ParseWebCatalog(
            "# comment\n3070290044 | https://example.org/other/ze_map.zip\nhttps://example.org/maps/3070290045.zip\n- https://example.org/maps/3070290046_foo.zip)\n");
        Check(text.ContainsKey("3070290044") && text.ContainsKey("3070290045") && text.ContainsKey("3070290046"),
            "catalog TXT formats");
        var html = Catalog.ParseWebCatalog("<html><a href=\"3070290047_map.zip\">map</a><a href='other.zip'>x</a></html>",
            "https://example.org/dir/");
        Check(html.TryGetValue("3070290047", out var htmlEntry) &&
              htmlEntry?.Url == "https://example.org/dir/3070290047_map.zip", "catalog HTML href resolved");
        var compact = Catalog.ParseWebCatalog("{\"3070290048\":\"https://example.org/3070290048.zip\"}");
        Check(compact.ContainsKey("3070290048"), "catalog compact object");
        var source1 = Catalog.ParseWebCatalog(
            "{\"maps\":[{\"id\":\"ze_css_test\",\"game\":\"css\",\"url\":\"https://example.org/css/ze_css_test.zip\"," +
            "\"title\":\"CSS Escape\",\"author\":\"Mapper\",\"mode\":\"ze\"}," +
            "{\"id\":\"surf_csgo\",\"game\":\"csgo\",\"url\":\"https://example.org/csgo/surf_csgo.zip\",\"mode\":\"surf\"}]}");
        Check(source1.TryGetValue("css:ze_css_test", out var cssEntry) && cssEntry?.Game == "css" &&
              cssEntry.Mode == "ZE" && cssEntry.Author == "Mapper", "catalog Source1 CSS entry is game-aware");
        Check(source1.TryGetValue("csgo:surf_csgo", out var csgoEntry) && csgoEntry?.Mode == "SURF",
            "catalog Source1 CS:GO entry keeps extended mode");
        var merged = Catalog.ParseWebCatalog(
            "{\"maps\":[{\"id\":\"kz_legacy\",\"game\":\"css\",\"url\":\"https://example.org/kz.zip\",\"mode\":\"kz\"}," +
            "{\"id\":\"bhop_legacy\",\"game\":\"csgo\",\"url\":\"https://example.org/bhop.zip\",\"mode\":\"BHOP\"}," +
            "{\"id\":\"mg_legacy\",\"game\":\"css\",\"url\":\"https://example.org/mg.zip\",\"mode\":\"mg\"}," +
            "{\"id\":\"coop_legacy\",\"game\":\"csgo\",\"url\":\"https://example.org/coop.zip\",\"mode\":\"COOP\"}]}");
        Equal(merged["css:kz_legacy"].Mode, "KZ_BHOP", "catalog legacy KZ mode migrated");
        Equal(merged["csgo:bhop_legacy"].Mode, "KZ_BHOP", "catalog legacy BHOP mode migrated");
        Equal(merged["css:mg_legacy"].Mode, "MG_COOP", "catalog legacy MG mode migrated");
        Equal(merged["csgo:coop_legacy"].Mode, "MG_COOP", "catalog legacy COOP mode migrated");
        Throws<CatalogError>(() => Catalog.ParseWebCatalog("   "), "catalog empty rejected");
        Throws<CatalogError>(() => Catalog.ParseWebCatalog("not a catalog at all"), "catalog no maps rejected");
    }

    private static void TestCoreHelpers()
    {
        Equal(CoreLib.Human(0), "0 B", "human 0");
        Equal(CoreLib.Human(1024), "1.0 KB", "human 1024");
        Equal(CoreLib.Human(1536), "1.5 KB", "human 1536");
        Equal(CoreLib.ModeOf("ze_test_v1"), "ZE", "mode ze prefix");
        Equal(CoreLib.ModeOf("Zombie Escape: Test"), "ZE", "mode words");
        Equal(CoreLib.ModeOf("random"), "OTHER", "mode other");
        Equal(CoreLib.ModeOf("mg_mini"), "MG_COOP", "mode mg prefix merged into MG_COOP");
        Equal(CoreLib.ModeOf("coop_campaign"), "MG_COOP", "mode coop prefix merged into MG_COOP");
        Equal(CoreLib.ModeOf("kz_course"), "KZ_BHOP", "mode kz prefix merged into KZ_BHOP");
        Equal(CoreLib.ModeOf("surf_utopia"), "SURF", "mode surf prefix");
        Equal(CoreLib.ModeOf("bhop_badges"), "KZ_BHOP", "mode bhop prefix merged into KZ_BHOP");
        Equal(CoreLib.ModeOf("bunnyhop_meadow"), "KZ_BHOP", "mode bunnyhop prefix merged into KZ_BHOP");
        Equal(CoreLib.ModeOf("Cooperative Story"), "MG_COOP", "mode cooperative words");
        Equal(CoreLib.ModeOf("Co-op Story"), "MG_COOP", "mode co-op words");
        Equal(CoreLib.ModeOf("Coop mode map"), "MG_COOP", "mode coop mode words");
        Equal(CoreLib.ModeOf("Mini game arena"), "MG_COOP", "mode mini game words");
        Equal(CoreLib.ModeOf("Minigame arena"), "MG_COOP", "mode minigame words");
        Equal(CoreLib.ModeOf("Kreedz Climbing"), "KZ_BHOP", "mode Kreedz words");
        Equal(CoreLib.ModeOf("Surf Utopia"), "SURF", "mode surf words");
        Equal(CoreLib.ModeOf("Bunny Hop"), "KZ_BHOP", "mode bunny hop words");
        Equal(CoreLib.ModeOf("Bunnyhop Meadow"), "KZ_BHOP", "mode bunnyhop words");
        Equal(CoreLib.ModeOf("Bhop Records"), "KZ_BHOP", "mode bhop words");
        Equal(CoreLib.ModeOf("ze_surf_froyo"), "ZE", "mode ze priority over surf inside name");
        Equal(CoreLib.ModeOf("zm_surf_castle"), "ZM", "mode zm priority over surf");
        Equal(CoreLib.ModeOf("surf_zombie_escape"), "ZE", "mode ze words win even when surf_ is the first prefix");
        Equal(CoreLib.ModeOf("mg_coop_zombie_survival"), "ZM", "mode zm words win even when mg_ is the first prefix");
        Equal(CoreLib.ModeOf("surf_test", "Zombie Escape"), "ZE", "mode ZE from title wins over surf prefix in map name");
        Equal(CoreLib.ModeOf("mg_surf_arena"), "MG_COOP", "mode mg prefix wins over surf inside name");
        Equal(CoreLib.ModeOf("kz_bhop_course"), "KZ_BHOP", "mode kz prefix merged");
        Equal(CoreLib.ModeOf("Zombie Escape", "Surf Bhop"), "ZE", "mode ZE words win over other keywords");
        Check(CoreLib.Modes.SequenceEqual(new[] { "ALL", "ZE", "ZM", "MG_COOP", "SURF", "KZ_BHOP", "OTHER" }),
            "mode filter list is exactly ALL, ZE, ZM, MG_COOP, SURF, KZ_BHOP, OTHER");
        Check(CoreLib.Modes.All(mode => CoreLib.ModeOrder.ContainsKey(mode)) &&
              CoreLib.ModeOrder["ZE"] < CoreLib.ModeOrder["ZM"] && CoreLib.ModeOrder["ZM"] < CoreLib.ModeOrder["MG_COOP"] &&
              CoreLib.ModeOrder["MG_COOP"] < CoreLib.ModeOrder["SURF"] && CoreLib.ModeOrder["SURF"] < CoreLib.ModeOrder["KZ_BHOP"] &&
              CoreLib.ModeOrder["KZ_BHOP"] < CoreLib.ModeOrder["OTHER"], "mode order updated for merged modes");
        Equal(CoreLib.NormalizeMode("KZ"), "KZ_BHOP", "mode migration KZ");
        Equal(CoreLib.NormalizeMode("bhop"), "KZ_BHOP", "mode migration bhop lowercase");
        Equal(CoreLib.NormalizeMode("MG"), "MG_COOP", "mode migration MG");
        Equal(CoreLib.NormalizeMode("coop"), "MG_COOP", "mode migration coop lowercase");
        Equal(CoreLib.NormalizeMode("ALL"), "", "mode ALL is filter only");
        Equal(CoreLib.NormalizeMode("garbage"), "", "mode garbage rejected");
        var priorityMap = CoreLib.NewMap("mode-priority");
        priorityMap.MapName = "surf_froyo";
        priorityMap.Title = "Zombie Escape";
        priorityMap.Tags = "mg coop bhop";
        CoreLib.RecomputeMode(priorityMap);
        Equal(priorityMap.Mode, "ZE", "recompute mode: ZE title wins over surf/mg/coop/bhop substrings");
        var missing = CoreLib.NewMap("100");
        Equal(CoreLib.StatusOf(missing), "missing", "status missing");
        var installed = CoreLib.NewMap("101");
        installed.Installed = true;
        installed.HasVpk = true;
        installed.WsUpdated = 1000;
        installed.LocalTs = 1000;
        Equal(CoreLib.StatusOf(installed), "ok", "status ok by date");
        var unverified = CoreLib.NewMap("102");
        unverified.Installed = true;
        unverified.HasVpk = true;
        Equal(CoreLib.StatusOf(unverified), "unverified", "status unverified");
        var update = CoreLib.NewMap("103");
        update.Installed = true;
        update.HasVpk = true;
        update.WsUpdated = 2_000_000_000;
        update.LocalTs = 1_000_000_000;
        update.WsSize = 10_000_000;
        update.VpkSize = 1_000_000;
        update.FetchedAt = 1;
        Equal(CoreLib.StatusOf(update), "update", "status update");
        update.VpkSize = 9_990_000;
        Equal(CoreLib.StatusOf(update), "ok", "status ok by size tolerance");

        var maps = new Dictionary<string, MapInfo>();
        var m1 = CoreLib.NewMap("100");
        m1.Title = "Zombie Escape Alpha";
        m1.Mode = "ZE";
        m1.MapNames = new List<string> { "ze_alpha" };
        m1.Favorite = true;
        var m2 = CoreLib.NewMap("20");
        m2.Title = "Minigame Beta";
        m2.Mode = "MG";
        var m3 = CoreLib.NewMap("abc");
        m3.Title = "Alpha Other";
        m3.Mode = "OTHER";
        maps["100"] = m1;
        maps["20"] = m2;
        maps["abc"] = m3;
        var sorted = CoreLib.FilterAndSort(maps, "ALL", "");
        Check(sorted.Select(m => m.Id).SequenceEqual(new[] { "20", "100", "abc" }), "filter numeric sort");
        Equal(CoreLib.FilterAndSort(maps, "ZE", "").Count, 1, "filter mode");
        Equal(CoreLib.FilterAndSort(maps, "ALL", "ze_alpha").Count, 1, "filter map name search");
        Equal(CoreLib.FilterAndSort(maps, "ALL", "", favoritesOnly: true).Count, 1, "filter favorites");
        Equal(CoreLib.FilterAndSort(maps, "ALL", "", onlyIds: new[] { "20", "abc" }).Count, 2, "filter custom group");
        var pages = CoreLib.PageNumbers(5, 12);
        Check(pages.Contains(null) && pages.Contains(1) && pages.Contains(12) && pages.Contains(5), "page numbers window");
        Check(CoreLib.PageNumbers(1, 3).SequenceEqual(new int?[] { 1, 2, 3 }), "page numbers small");
        Equal(CoreLib.ParseKv("\"AppWorkshop\" { \"WorkshopItemsInstalled\" { \"123\" { \"timeupdated\" \"1700000000\" } } }")
            is Dictionary<string, object?>, true, "parse kv");
        Equal(SteamRef.ParseCollectionRef("https://steamcommunity.com/sharedfiles/filedetails/?id=3070290043"), "3070290043",
            "collection link parse");
        Equal(SteamRef.ParseCollectionRef("3070290043"), "3070290043", "collection id parse");
        Throws<CollectionError>(() => SteamRef.ParseCollectionRef("https://example.org/x?id=1"), "collection bad link");
    }

    private static void TestLocalGamesAndInfo()
    {
        string root = Path.Combine(_scratch, "local-games");
        string custom = Path.Combine(root, "my-maps");
        var metaPaths = RuntimePaths.Discover(Path.Combine(root, "profile"));
        Directory.CreateDirectory(custom);
        void MakeBsp(string path, int version)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var bytes = new List<byte>(Encoding.ASCII.GetBytes("VBSP"));
            bytes.AddRange(BitConverter.GetBytes(version));
            bytes.AddRange(new byte[64]);
            File.WriteAllBytes(path, bytes.ToArray());
        }
        MakeBsp(Path.Combine(custom, "ze_css_test.bsp"), 20);
        MakeBsp(Path.Combine(custom, "nested", "surf_csgo.bsp"), 21);
        MakeBsp(Path.Combine(custom, "coop_campaign.bsp"), 99); // неизвестная версия без подсказки в пути
        MakeBsp(Path.Combine(custom, "bhop_arena.bsp"), 21);
        File.WriteAllBytes(Path.Combine(custom, "kz_tower.vpk"),
            BuildVpk(("maps", "kz_tower", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        Equal(PathStandard.Normalize("c:/program files (x86)/steam\\steamapps"),
            @"C:\program files (x86)\steam\steamapps", "paths: uppercase drive and backslashes");
        var detectedRoots = CoreLib.DetectDirs();
        if (detectedRoots.Count == 0)
        {
            Console.WriteLine("SKIP autosearch: Steam directories are absent on this machine");
        }
        else
        {
            Check(detectedRoots.All(p => p == PathStandard.Normalize(p) &&
                  !p.Contains('/') && p.EndsWith("steamapps", StringComparison.OrdinalIgnoreCase)),
                "autosearch returns canonical steamapps directories");
        }
        var found = GameMapLibrary.Scan(custom, new List<GameMapFolder>(), metaPaths.Base);
        var css = found.FirstOrDefault(map => map.Id == "css:ze_css_test");
        Check(css is not null && css.Game == "css" && css.Mode == "ZE" && css.InfoBacked,
            "local games: CSS BSP v20 recognized as ze");
        Check(found.Any(map => map.Id == "csgo:surf_csgo" && map.Game == "csgo" && map.Mode == "SURF"),
            "local games: CS:GO BSP v21 recognized as surf");
        Check(found.Any(map => map.Id == "csgo:bhop_arena" && map.Mode == "KZ_BHOP"),
            "local games: bhop mode recognized as merged KZ_BHOP");
        Check(found.Any(map => map.Id == "cs2:kz_tower" && map.Game == "cs2" && map.Mode == "KZ_BHOP"),
            "local games: VPK recognized as CS2 and merged KZ_BHOP");
        Check(!found.Any(map => map.RawId == "coop_campaign"), "local games: unknown BSP version without path hint skipped");
        Equal(found.Count(map => map.Mode == "OTHER"), 0, "local games: priority modes detected");

        // Штатная карта установленной игры защищена от удаления, личная - нет.
        string installDir = Path.Combine(root, "Counter-Strike Source");
        string mapsDir = Path.Combine(installDir, "cstrike", "maps");
        MakeBsp(Path.Combine(mapsDir, "ze_core.bsp"), 20);
        string exe = Path.Combine(installDir, "hl2.exe");
        File.WriteAllBytes(exe, new byte[] { 1, 2, 3 });
        var install = new GameMapFolder { Game = MapGames.Css, MapsDir = mapsDir, GameDir = installDir, Executable = exe };
        var installs = new List<GameMapFolder> { install };
        var core = GameMapLibrary.Scan(null, installs, metaPaths.Base).FirstOrDefault(map => map.RawId == "ze_core");
        Check(core is not null && core.Builtin && !css!.Builtin, "local games: core protected, custom folder not");
        Equal(GameMapLibrary.FindInstall(core!, installs)?.MapsDir, mapsDir, "local games: owner install found");
        string steamExe = @"C:\Steam\steam.exe";
        var cssCommand = GameMapLibrary.BuildLaunchCommand(install, MapGames.Css, steamExe, "ze_core");
        Check(cssCommand.SequenceEqual(new[] { steamExe, "-applaunch", "240", "-insecure", "-console", "+map", "ze_core" }),
            "local games: CSS launch only via Steam app 240 with -insecure before +map");
        var csgoCommand = GameMapLibrary.BuildLaunchCommand(install, MapGames.Csgo, steamExe, "surf_x");
        Check(csgoCommand.SequenceEqual(new[] { steamExe, "-applaunch", "4465480", "-insecure", "-console", "+map", "surf_x" }),
            "local games: CS:GO launch only via Steam app 4465480 with -insecure before +map");
        Check(!cssCommand.Contains(exe) && !csgoCommand.Contains(exe), "local games: direct game exe never used for launch");
        var cs2Command = GameMapLibrary.BuildLaunchCommand(new GameMapFolder { Game = MapGames.Cs2 },
            MapGames.Cs2, @"C:\Steam\steam.exe", "de_dust2");
        Check(cs2Command.SequenceEqual(new[] { @"C:\Steam\steam.exe", "-applaunch", "730", "-insecure", "+map", "de_dust2" }),
            "local games: CS2 launch stays through Steam");
        Throws<ArgumentException>(() => GameMapLibrary.BuildLaunchCommand(install, MapGames.Css, steamExe, "+quit"),
            "local games: invalid map name rejected");
        Throws<ArgumentException>(() => GameMapLibrary.BuildLaunchCommand(install, MapGames.Css, "", "ze_core"),
            "local games: launch without steam.exe rejected");
        Throws<ArgumentException>(() => LaunchGuard.ValidateInsecureCommand(MapGames.Css,
                new[] { steamExe, "-applaunch", "240", "-console", "+map", "ze_core" }),
            "launch guard: command without -insecure rejected");
        Throws<ArgumentException>(() => LaunchGuard.ValidateInsecureCommand(MapGames.Csgo,
                new[] { steamExe, "-applaunch", "4465480", "+map", "surf_x", "-insecure" }),
            "launch guard: -insecure after +map rejected");
        Throws<ArgumentException>(() => LaunchGuard.ValidateInsecureCommand(MapGames.Css,
                new[] { steamExe, "-applaunch", "4465480", "-insecure", "+map", "ze_core" }),
            "launch guard: wrong Steam app id rejected");
        Throws<ArgumentException>(() => LaunchGuard.ValidateInsecureCommand(MapGames.Css,
                new[] { exe, "-game", "cstrike", "-insecure", "+map", "ze_core" }),
            "launch guard: direct game executable rejected");

        // niceslop_info_<id>: имя содержит ID, внутри - полные сведения и автор/размер.
        var authored = found.First(map => map.Id == "css:ze_css_test");
        authored.Favorite = true;
        authored.Author = "Mapper";
        Check(Storage.SaveMapInfo(authored, metaPaths), "niceslop_info: custom map saved");
        string infoPath = GameMapLibrary.InfoPath(authored, metaPaths.Base);
        Equal(Path.GetFileName(infoPath), "niceslop_info_css_ze_css_test", "niceslop_info: filename includes full game-aware map id");
        Check(File.Exists(infoPath), "niceslop_info: file exists in app profile");
        Check(!File.Exists(Path.Combine(custom, "niceslop_info_css_ze_css_test")),
            "niceslop_info: scanner leaves user map folder untouched");
        var readBack = GameMapLibrary.ReadInfo(infoPath);
        Check(readBack is not null && readBack.Favorite && readBack.Author == "Mapper" &&
              readBack.InfoVersion == 1, "niceslop_info: metadata round trip");
        Check(GameMapLibrary.Scan(custom, new List<GameMapFolder>(), metaPaths.Base).First(map => map.Id == "css:ze_css_test").Favorite,
            "niceslop_info: rescan restores favorite");

        // Старый общий niceslop_info.json мигрирует в именованный файл Workshop-карты.
        string workshopDir = Path.Combine(root, "730", "1234567");
        Directory.CreateDirectory(workshopDir);
        string oldMarker = Path.Combine(workshopDir, "niceslop_info.json");
        File.WriteAllText(oldMarker, "{\"version_ts\":1760000000,\"download_source\":\"web\"}");
        var legacy = CoreLib.NewMap("1234567");
        legacy.RawId = "1234567";
        legacy.Game = MapGames.Cs2;
        legacy.LocalPath = workshopDir;
        legacy.RawId = "1234567";
        legacy.Installed = true;
        legacy.HasVpk = true;
        legacy.LocalKind = "workshop";
        Check(Storage.SaveMapInfo(legacy, metaPaths), "niceslop_info: legacy marker migrated");
        string migrated = GameMapLibrary.InfoStoragePath("1234567", metaPaths.Base);
        Check(File.Exists(migrated) && File.Exists(oldMarker), "niceslop_info: data copied to profile, game folder kept read-only");
        Check(File.ReadAllText(migrated).Contains("\"version_ts\": 1760000000"), "niceslop_info: old version_ts preserved");
    }

    private static void TestLocalMedia()
    {
        var missing = LocalMapMedia.Load(Path.Combine(_scratch, "media-missing"));
        Equal(0, missing.Count, "local media: missing folder is empty");
        Check(!missing.HadErrors, "local media: missing folder is not an error");

        string broken = Path.Combine(_scratch, "media-broken");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "broken.vpk"), "this is not a VPK archive");
        var failed = LocalMapMedia.Load(broken);
        Equal(0, failed.Count, "local media: broken archive yields no images");
        Check(failed.HadErrors, "local media: broken archive is reported without an exception");

        // Небольшая текстура из тестовых материалов ValveResourceFormat:
        // упаковываем её в синтетический VPK и проверяем полный путь декодирования.
        string fixture = Path.Combine(FindWorkspaceRoot(), "ValveResourceFormat-master", "Tests", "Files",
            "Textures", "BC7_testgrid_color_tga_2d6cc34.vtex_c");
        if (!File.Exists(fixture))
        {
            Console.WriteLine("SKIP local media decode: fixture is absent");
            return;
        }
        string folder = Path.Combine(_scratch, "media-packed");
        Directory.CreateDirectory(folder);
        byte[] texture = File.ReadAllBytes(fixture);
        string archive = Path.Combine(folder, "demo.vpk");
        using (var package = new Package())
        {
            // Канонический кадр, его хеш-копия и уменьшенный ряд: остаться должен один 1080p.
            package.AddFile("panorama/images/map_icons/screenshots/1080p/demo_map_1_png.vtex_c", texture);
            package.AddFile("panorama/images/map_icons/screenshots/1080p/demo_map_1_png_png_0123abcd.vtex_c", texture);
            package.AddFile("panorama/images/map_icons/screenshots/360p/demo_map_1_png.vtex_c", texture);
            package.AddFile("panorama/images/map_icons/screenshots/1080p/mcp_idle_png.vtex_c", texture);
            package.AddFile("panorama/images/overheadmaps/demo_map_radar_tga.vtex_c", texture);
            package.AddFile("panorama/images/overheadmaps/demo_map_radar_tga_0123abcd.vtex_c", texture);
            package.AddFile("panorama/images/overheadmaps/mcp_idle_radar_psd.vtex_c", texture);
            package.Write(archive);
        }
        var media = LocalMapMedia.Load(folder, "demo_map");
        Equal(1, media.Screenshots.Count, "local media: one canonical 1080p screenshot");
        Equal(1, media.Radars.Count, "local media: one canonical radar");
        Equal(2, media.Count, "local media: total image count");
        var mediaFromFile = LocalMapMedia.LoadFile(archive, "demo_map");
        Check(mediaFromFile.Screenshots.Count == 1 && mediaFromFile.Radars.Count == 1 && mediaFromFile.Count == 2,
            "local media: single VPK file loads its shots and radar without scanning sibling files");
        Check(!media.HadErrors, "local media: synthetic VPK decoded without errors");
        Check(media.Screenshots[0].EntryPath.EndsWith("demo_map_1_png", StringComparison.Ordinal),
            "local media: canonical screenshot wins over hashed copy");
        Check(media.Radars[0].EntryPath.EndsWith("demo_map_radar_tga", StringComparison.Ordinal),
            "local media: canonical radar wins over hashed copy");
        Equal(512, media.Screenshots[0].Width, "local media: texture width decoded by VRF");
        Equal(512, media.Screenshots[0].Height, "local media: texture height decoded by VRF");
        Equal("image/jpeg", media.Screenshots[0].ContentType, "local media: screenshot is compact JPEG");
        Equal("image/png", media.Radars[0].ContentType, "local media: radar keeps PNG");
        Check(media.Screenshots[0].Data.Length > 3 && media.Screenshots[0].Data[0] == 0xFF &&
              media.Screenshots[0].Data[1] == 0xD8, "local media: screenshot has JPEG signature");
        Check(media.Radars[0].Data.Length > 8 && media.Radars[0].Data[0] == 0x89 &&
              media.Radars[0].Data[1] == 0x50, "local media: radar has PNG signature");
        try
        {
            using var stream = new MemoryStream(media.Screenshots[0].Data, writable: false);
            using var image = Image.FromStream(stream);
            Check(image.Width == 512 && image.Height == 512, "local media: WinForms can open decoded screenshot");
        }
        catch (Exception error)
        {
            Console.WriteLine("  image error: " + error.Message);
            Check(false, "local media: WinForms can open decoded screenshot");
        }
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Throws<OperationCanceledException>(() => LocalMapMedia.Load(folder, "demo_map", cancelled.Token),
            "local media: cancelled read throws cancellation");
    }

    private static void TestVpk()
    {
        string root = Path.Combine(_scratch, "vpk");
        Directory.CreateDirectory(root);
        try
        {
            byte[] innerA = BuildVpk(("maps", "ze_pack_a", "vmap_c", Encoding.UTF8.GetBytes("world-a")));
            byte[] innerB = BuildVpk(("maps", "zm_pack_b", "vmap_c", Encoding.UTF8.GetBytes("world-b")));
            byte[] innerPrefab = BuildVpk(("maps/prefabs", "garnilo", "vmap_c", Encoding.UTF8.GetBytes("prefab")));
            byte[] wrapper = BuildVpk(
                ("maps", "ze_pack_a", "vpk", innerA),
                ("maps", "zm_pack_b", "vpk", innerB),
                ("maps/prefabs", "garnilo", "vpk", innerPrefab));
            Directory.CreateDirectory(Path.Combine(root, "pack"));
            File.WriteAllBytes(Path.Combine(root, "pack", "pack.vpk"), wrapper);
            var pack = CoreLib.ScanVpk(Path.Combine(root, "pack"));
            Equal(pack.MapName, "ze_pack_a", "vpk nested primary map");
            Check(pack.MapNames.SequenceEqual(new[] { "ze_pack_a", "zm_pack_b" }), "vpk nested maps list");
            Check(pack.Prefabs.SequenceEqual(new[] { "garnilo" }), "vpk nested prefab list");
            Equal(pack.VpkName, "pack.vpk", "vpk nested top vpk name");
            Equal(pack.MapSrc, "vpk", "vpk map src");

            Directory.CreateDirectory(Path.Combine(root, "simple"));
            File.WriteAllBytes(Path.Combine(root, "simple", "ze_test.vpk"),
                BuildVpk(("maps", "ze_test", "vmap_c", Encoding.UTF8.GetBytes("world"))));
            var simple = CoreLib.ScanVpk(Path.Combine(root, "simple"));
            Equal(simple.MapName, "ze_test", "vpk own map name from stem");
            Check(simple.MapNames.SequenceEqual(new[] { "ze_test" }), "vpk own map list");
            Equal(simple.VpkName, "ze_test.vpk", "vpk own vpk_name");

            Directory.CreateDirectory(Path.Combine(root, "sky"));
            File.WriteAllBytes(Path.Combine(root, "sky", "ze_skybox.vpk"),
                BuildVpk(("maps", "ze_skybox", "vmap_c", Encoding.UTF8.GetBytes("sky"))));
            var sky = CoreLib.ScanVpk(Path.Combine(root, "sky"));
            Check(sky.Skyboxes.SequenceEqual(new[] { "ze_skybox" }) && sky.MapNames.Count == 0, "vpk skybox classification");
            Equal(sky.MapName, "ze_skybox", "vpk skybox fallback primary");

            // Папка карты с одним VPK: проверяем определение локальной версии и кэш.
            string mapFolder = Path.Combine(root, "ws", "3070290043");
            Directory.CreateDirectory(mapFolder);
            File.WriteAllBytes(Path.Combine(mapFolder, "ze_test.vpk"),
                BuildVpk(("maps", "ze_test", "vmap_c", Encoding.UTF8.GetBytes("world"))));
            // Старый маркер из папки карты: только чтение для первичной миграции.
            File.WriteAllText(Path.Combine(mapFolder, "niceslop_info.json"),
                "{\"version_ts\":1767268800,\"steam_time_updated_at_download\":1767268700," +
                "\"download_source\":\"web\",\"source\":\"https://example.org/maps/3070290043.zip\"," +
                "\"archive\":\"3070290043.zip\",\"downloaded_at\":1767268900}");
            var marker = CoreLib.ReadMarker(mapFolder);
            Equal(marker["download_source"]?.GetValue<string>(), "web", "marker download source");
            var local = CoreLib.InspectFolder(mapFolder, "3070290043");
            Check(local is not null && local.HasVpk && local.MapName == "ze_test" && local.Size > 0, "inspect folder");
            if (local is not null)
            {
                Equal(local.DownloadSource, "web", "inspect local download source");
                Equal(local.DlWsTs, 1767268700L, "inspect marker steam timestamp");
                Equal(local.LocalTs, 1767268800L, "inspect marker version timestamp");
                var reused = CoreLib.InspectFolder(mapFolder, "3070290043", prior: local);
                Check(reused is not null && reused.Reused, "inspect folder cache reused");
                var forced = CoreLib.InspectFolder(mapFolder, "3070290043", prior: local, force: true);
                Check(forced is not null && !forced.Reused, "inspect folder force rescan");
            }
            Check(CoreLib.InspectFolder(Path.Combine(root, "ws", "999999"), "999999") is null, "inspect absent folder");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static byte[] BuildVpk(params (string Dir, string Name, string Ext, byte[] Data)[] entries)
    {
        var tree = new MemoryStream();
        var data = new MemoryStream();
        void WriteString(string value)
        {
            tree.Write(Encoding.UTF8.GetBytes(value));
            tree.WriteByte(0);
        }
        foreach (var extGroup in entries.GroupBy(entry => entry.Ext.ToLowerInvariant()))
        {
            WriteString(extGroup.Key);
            foreach (var dirGroup in extGroup.GroupBy(entry => entry.Dir))
            {
                WriteString(dirGroup.Key);
                foreach (var entry in dirGroup)
                {
                    WriteString(entry.Name);
                    uint offset = (uint)data.Length;
                    data.Write(entry.Data);
                    tree.Write(BitConverter.GetBytes((uint)0));
                    tree.Write(BitConverter.GetBytes((ushort)0));
                    tree.Write(BitConverter.GetBytes((ushort)0x7FFF));
                    tree.Write(BitConverter.GetBytes(offset));
                    tree.Write(BitConverter.GetBytes((uint)entry.Data.Length));
                    tree.Write(BitConverter.GetBytes((ushort)0xFFFF));
                }
                WriteString("");
            }
            WriteString("");
        }
        WriteString("");
        byte[] treeBytes = tree.ToArray();
        using var result = new MemoryStream();
        result.Write(BitConverter.GetBytes(0x55AA1234u));
        result.Write(BitConverter.GetBytes(1u));
        result.Write(BitConverter.GetBytes((uint)treeBytes.Length));
        result.Write(treeBytes);
        result.Write(data.ToArray());
        return result.ToArray();
    }

    private static void TestZip()
    {
        string root = Path.Combine(_scratch, "zip");
        Directory.CreateDirectory(root);
        try
        {
            string goodZip = Path.Combine(root, "good.zip");
            using (var zip = ZipFile.Open(goodZip, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("root/sub/hello.txt");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("hello");
            }
            string dest = Path.Combine(root, "out");
            using (var zip = ZipFile.OpenRead(goodZip))
            {
                CoreLib.SafeExtract(zip, dest);
            }
            Check(File.Exists(Path.Combine(dest, "sub", "hello.txt")), "safe extract strips single root");

            string evilZip = Path.Combine(root, "evil.zip");
            using (var zip = ZipFile.Open(evilZip, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("../evil.txt");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("evil");
            }
            string dest2 = Path.Combine(root, "out2");
            Throws<ArgumentException>(() =>
            {
                using var zip = ZipFile.OpenRead(evilZip);
                CoreLib.SafeExtract(zip, dest2);
            }, "safe extract rejects traversal");
            Check(!File.Exists(Path.Combine(root, "evil.txt")), "safe extract no traversal file");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static void TestStorageAndLanguages(string tempRoot)
    {
        string home = Path.Combine(tempRoot, "home");
        var paths = RuntimePaths.Discover(home);
        var report = Storage.SyncDocuments(paths);
        Check(report.Ok && File.Exists(Path.Combine(home, "readme.md")) &&
              File.Exists(Path.Combine(home, "credits.md")) && File.Exists(Path.Combine(home, "license")),
            "storage sync embedded documents");
        string docsText = File.ReadAllText(Path.Combine(home, "readme.md")) + File.ReadAllText(Path.Combine(home, "credits.md"));
        Check(docsText.Contains("NiceSlop: map manager") && docsText.Contains("MIT"), "documents new brand and license");
        Check(File.ReadAllText(Path.Combine(home, "license")).Contains("MIT License"), "embedded license is MIT");

        var created = Languages.EnsureLanguageFiles(paths.Languages);
        Check(created.Contains("readme.txt") && created.Contains("_template.json"), "language files created");
        var loaded = Languages.LoadLanguages(paths.Languages);
        Check(loaded.Registry.ContainsKey("ru") && loaded.Registry.ContainsKey("en") && loaded.Messages.Count == 0,
            "languages builtin loaded");
        Languages.SetActiveRegistry(loaded.Registry);
        Check(Languages.Tr("ru", "settings_title").Contains("NiceSlop: map manager"), "translation uses new brand");
        Check(!Languages.Tr("ru", "about_text").Contains("уставшей нейронки") &&
              !Languages.Tr("en", "about_text").Contains("tired neural network"),
            "About: tired-neural phrase removed ru/en");
        Check(Languages.Tr("ru", "cloud_ok", ("source", "Тест"), ("n", 3)).Contains("Тест") &&
              Languages.Tr("ru", "cloud_ok", ("source", "Тест"), ("n", 3)).Contains("3"), "translation placeholders");
        Check(Languages.ModeLabel("en", "ZE") == "ZE", "mode label");
        Equal(Languages.ModeLabel("ru", "MG_COOP"), "MG & COOP", "mode label merged MG_COOP");
        Equal(Languages.ModeLabel("ru", "KZ_BHOP"), "KZ & BHOP", "mode label merged KZ_BHOP");
        Equal(Languages.Tr("ru", "missing_key_xyz"), "missing_key_xyz", "translation missing key fallback");
        // Пользовательский язык с ошибкой не ломает остальные.
        File.WriteAllText(Path.Combine(paths.Languages, "de.json"),
            "{\"code\":\"de\",\"name\":\"Deutsch\",\"strings\":{\"settings_btn\":\"Einstellungen\"}}");
        File.WriteAllText(Path.Combine(paths.Languages, "broken.json"), "{ not json");
        var withExternal = Languages.LoadLanguages(paths.Languages);
        Check(withExternal.Registry.ContainsKey("de") && withExternal.Messages.Count == 1, "external language loaded, broken reported");
        Languages.SetActiveRegistry(withExternal.Registry);
        Equal(Languages.Tr("de", "settings_btn"), "Einstellungen", "external translation used");
        Equal(Languages.Tr("de", "help_title"), Languages.Lookup("en", "help_title"), "external falls back to english");
        Languages.SetActiveRegistry(loaded.Registry);

        string ws = Path.Combine(tempRoot, "workshop");
        string mapFolder = Path.Combine(ws, "3070290043");
        Directory.CreateDirectory(mapFolder);
        File.WriteAllBytes(Path.Combine(mapFolder, "ze_test.vpk"),
            BuildVpk(("maps", "ze_test", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        var state = Storage.LoadState(paths);
        Check(state.LoadIssues.Count == 0, "fresh profile loads without storage issues");
        state.Config.WorkshopPath = ws;
        state.LocalRoot = Storage.NormalizeRoot(ws);
        state.Config.YandexUrl = "https://disk.yandex.ru/d/test";
        state.Config.CustomGroups.Add(Groups.Create(state.Config.CustomGroups, "Мои карты"));
        var marker = Storage.WriteDownloadMarker(paths, mapFolder, "3070290043", 1767268800, 1767268700, "ze_test",
            "https://example.org/maps/3070290043.zip", "web", "3070290043.zip", 1767268900);
        Check(!Directory.EnumerateFiles(mapFolder).Any(file => Path.GetFileName(file).StartsWith("niceslop_info", StringComparison.OrdinalIgnoreCase)),
            "download marker: no service files written into the Workshop map folder");
        Check(marker.VersionTs == 1767268800 && marker.DlWsTs is null && marker.DownloadSource == "web" &&
              marker.SourceUrl == "https://example.org/maps/3070290043.zip" && marker.Archive == "3070290043.zip" &&
              marker.DownloadedAt == 1767268900, "download marker: archive fields stored in profile document without fake steam stamp");
        // Даже если в папке остался старый маркер с другими значениями, после переноса в профиль
        // он не читается и не изменяется: источник данных - только канонический документ.
        string staleLegacy = Path.Combine(mapFolder, "niceslop_info.json");
        const string staleLegacyText = "{\"version_ts\":1600000000,\"steam_time_updated_at_download\":1600000001,\"download_source\":\"steam\"}";
        File.WriteAllText(staleLegacy, staleLegacyText);
        var local = CoreLib.InspectFolder(mapFolder, "3070290043", metaBase: paths.Base);
        Check(local is not null, "inspect before save");
        if (local is not null)
        {
            Check(local.DownloadSource == "web" && local.LocalTs == 1767268800 && local.LocalSrc == "download marker" &&
                  local.DlWsTs is null && local.VersionTs == 1767268800,
                "download marker: canonical profile metadata drives local scan");
            Check(File.ReadAllText(staleLegacy) == staleLegacyText, "download marker: old marker in Workshop folder left untouched");
            state.LocalCache["3070290043"] = local;
            var map = CoreLib.NewMap("3070290043");
            map.Game = MapGames.Cs2;
            CoreLib.ApplyLocalRecord(map, local);
            map.Title = "Zombie Escape Test";
            map.Author = "Mapper";
            map.Favorite = true;
            state.Maps["3070290043"] = map;
            state.Cloud["3070290043"] = new CloudEntry
            {
                Source = "web", Path = "/3070290043.zip", Name = "3070290043.zip",
                Url = "https://example.org/maps/3070290043.zip", Size = 100, Modified = 1767268800,
                Title = "Zombie Escape Test", Mode = "ZE",
            };
            map.Cloud = state.Cloud["3070290043"];
            state.People["3070290043"] = new PersonEntry { Author = "Mapper", Ts = 123 };
            state.Profiles["76561198000000000"] = "MapperProfile";
            state.SourceCatalogs["web"] = new Dictionary<string, CloudEntry> { ["3070290043"] = state.Cloud["3070290043"] };
        }
        bool saved = Storage.SaveSnapshot(paths, state.ToSnapshot());
        Check(saved, "state snapshot saved");
        string canonicalPath = GameMapLibrary.InfoStoragePath("3070290043", paths.Base);
        Check(File.Exists(paths.Config) && File.Exists(paths.Index) && File.Exists(canonicalPath),
            "snapshot writes settings.json, single index.json and niceslop_info_<id>");
        Check(!File.Exists(paths.CacheMaps) && !File.Exists(paths.CacheCloud) && !File.Exists(paths.CacheLocal) &&
              !File.Exists(paths.CacheAuthors) && !File.Exists(Path.Combine(paths.Cache, "catalog_web.json")) &&
              !File.Exists(Path.Combine(paths.Cache, "catalog_yandex.json")) && !File.Exists(Path.Combine(paths.Cache, "catalog_steam.json")),
            "snapshot never writes legacy cache metadata files");
        string canonicalText = File.ReadAllText(canonicalPath, Encoding.UTF8);
        Check(canonicalText.Contains("Zombie Escape Test") && canonicalText.Contains("\"favorite\": true") &&
              canonicalText.Contains("\"author\": \"Mapper\"") && canonicalText.Contains("ze_test"),
            "canonical niceslop_info_<id> contains full map metadata");
        string indexText = File.ReadAllText(paths.Index, Encoding.UTF8);
        Check(indexText.Contains("\"source_catalogs\"") && indexText.Contains("\"local_scan\"") &&
              indexText.Contains("\"people\"") && indexText.Contains("\"profiles\"") && indexText.Contains("MapperProfile"),
            "single index holds catalogs, local scan and author data");
        string settingsText = File.ReadAllText(paths.Config);
        Check(settingsText.Contains("\"config_version\": 2") && settingsText.Contains("NiceSlop: map manager") &&
              !settingsText.Contains("Zombie Escape Test"),
            "settings document stays separate and contains no map metadata");
        var loadedState = Storage.LoadState(paths);
        Equal(loadedState.Config.WorkshopPath, ws, "state roundtrip workshop path");
        Equal(loadedState.Config.YandexUrl, "https://disk.yandex.ru/d/test", "state roundtrip url");
        Check(loadedState.Config.CustomGroups.Count == 1 && loadedState.Config.CustomGroups[0].Name == "Мои карты",
            "state roundtrip groups");
        Check(loadedState.Maps.TryGetValue("3070290043", out var restored) && restored.Favorite &&
              restored.Title == "Zombie Escape Test" && restored.Author == "Mapper" && restored.Installed &&
              restored.MapName == "ze_test" && restored.Cloud is not null && restored.Cloud.Source == "web",
            "state roundtrip map, favorite, author and cloud from canonical files");
        var persistedMarker = GameMapLibrary.ReadInfo(canonicalPath);
        Check(persistedMarker is not null && persistedMarker.VersionTs == 1767268800 && persistedMarker.DlWsTs is null &&
              persistedMarker.DownloadSource == "web" && persistedMarker.DownloadedAt == 1767268900 &&
              persistedMarker.Archive == "3070290043.zip" && persistedMarker.SourceUrl == "https://example.org/maps/3070290043.zip",
            "download marker: version, source and timestamps survive snapshot and reload in profile");
        Check(restored is not null && !restored.InfoBacked && CoreLib.StatusOf(restored) != "local",
            "workshop map loaded from profile document stays Workshop, not a local game map");
        Check(loadedState.People.TryGetValue("3070290043", out var person) && person.Author == "Mapper" &&
              loadedState.Profiles.GetValueOrDefault("76561198000000000") == "MapperProfile",
            "state roundtrip authors and profiles from index");
        Check(loadedState.SourceCatalogs.TryGetValue("web", out var webRoundtrip) && webRoundtrip.ContainsKey("3070290043"),
            "state roundtrip source catalog from index");
        Check(loadedState.LocalCache.TryGetValue("3070290043", out var localRoundtrip) && localRoundtrip.MapName == "ze_test" &&
              loadedState.LocalRoot == Storage.NormalizeRoot(ws), "state roundtrip local scan cache from index");
        var configDoc = JsonNode.Parse(settingsText)!.AsObject();
        Check(configDoc["_help"] is JsonObject && configDoc["sources"] is JsonObject, "settings document sections");
    }

    /// <summary>
    /// Загрузка через SteamCMD и запись метаданных не добавляют служебных файлов в папку Workshop.
    /// Версия, источник и даты сохраняются только в каноническом документе профиля NiceSlop.
    /// </summary>
    private static void TestWorkshopMetadataIsolation()
    {
        string root = Path.Combine(_scratch, "workshop-isolation");
        var paths = RuntimePaths.Discover(Path.Combine(root, "home"));
        string steamcmd = Path.Combine(root, "steamcmd");
        string pid = "3999000001";
        string source = Path.Combine(steamcmd, "steamapps", "workshop", "content", "730", pid);
        Directory.CreateDirectory(source);
        File.WriteAllBytes(Path.Combine(source, "ze_isolation.vpk"),
            BuildVpk(("maps", "ze_isolation", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        string destination = Path.Combine(root, "workshop", "content", "730");
        Directory.CreateDirectory(destination);
        string installed = SteamCmd.InstallWorkshopItem(steamcmd, pid, destination);
        Check(installed == Path.Combine(destination, pid) && File.Exists(Path.Combine(installed, "ze_isolation.vpk")),
            "workshop isolation: SteamCMD install copies the map VPK");
        Check(!Directory.EnumerateFileSystemEntries(installed).Any(entry => Path.GetFileName(entry).StartsWith("niceslop_info", StringComparison.OrdinalIgnoreCase)),
            "workshop isolation: SteamCMD install writes no markers or service files into game folder");
        // Обновление существующей карты: если не удалось сохранить метаданные в профиль,
        // новая папка удаляется, а прежняя версия возвращается на место.
        File.WriteAllText(Path.Combine(source, "new_version.vpk"), "new version data");
        bool metadataTried = false;
        bool installFailed = false;
        try
        {
            SteamCmd.InstallWorkshopItem(steamcmd, pid, destination, _ =>
            {
                metadataTried = true;
                throw new IOException("profile write denied");
            });
        }
        catch (IOException error) when (error.Message == "profile write denied")
        {
            installFailed = true;
        }
        Check(metadataTried && installFailed && File.Exists(Path.Combine(installed, "ze_isolation.vpk")) &&
              !File.Exists(Path.Combine(installed, "new_version.vpk")) && File.Exists(Path.Combine(installed, "ze_isolation.vpk")),
            "workshop isolation: metadata failure rolls back SteamCMD update to previous version");
        var saved = Storage.WriteDownloadMarker(paths, installed, pid, 1767268800, 1767268700, "",
            "steam", "steam", null, 1767268900, "steamcmd-anonymous");
        Check(saved.DlWsTs == 1767268700 && saved.DownloadSource == "steam" && saved.Method == "steamcmd-anonymous" &&
              saved.SourceUrl == "steam" && saved.DownloadedAt == 1767268900,
            "workshop isolation: download metadata saved in profile");
        Check(!Directory.EnumerateFileSystemEntries(installed).Any(entry => Path.GetFileName(entry).StartsWith("niceslop_info", StringComparison.OrdinalIgnoreCase)),
            "workshop isolation: writing download metadata leaves game folder untouched");
        string doc = GameMapLibrary.InfoStoragePath(pid, paths.Base);
        Check(File.Exists(doc) && File.ReadAllText(doc, Encoding.UTF8).Contains("\"method\": \"steamcmd-anonymous\""),
            "workshop isolation: canonical profile document contains former marker fields");
        var record = CoreLib.InspectFolder(installed, pid, force: true, metaBase: paths.Base);
        Check(record is not null && record.Reused == false && record.MapName == "ze_isolation" &&
              record.DownloadSource == "steam" && record.DlWsTs == 1767268700 && record.VersionTs == 1767268800 &&
              record.LocalTs == 1767268800 && record.LocalSrc == "download marker",
            "workshop isolation: local scan reads download metadata from canonical profile document");
        if (record is not null)
        {
            var map = CoreLib.NewMap(pid);
            map.Game = MapGames.Cs2;
            map.Title = "Isolation Test";
            map.Favorite = true;
            map.WsUpdated = 1767268700;
            CoreLib.ApplyLocalRecord(map, record);
            var cached = CoreLib.InspectFolder(installed, pid, prior: record, metaBase: paths.Base);
            Check(cached is not null && cached.Reused && cached.DownloadSource == "steam" && cached.VersionTs == 1767268800,
                "workshop isolation: cached scan keeps canonical download metadata");
            var state = new AppState { Config = AppConfig.CreateDefault() };
            state.Config.WorkshopPath = destination;
            state.LocalRoot = Storage.NormalizeRoot(destination);
            state.Maps[pid] = map;
            state.LocalCache[pid] = record;
            Check(Storage.SaveSnapshot(paths, state.ToSnapshot()), "workshop isolation: snapshot after download saved");
            var reloaded = Storage.LoadState(paths);
            Check(reloaded.Maps.TryGetValue(pid, out var restored) && restored.Favorite && restored.Title == "Isolation Test" &&
                  restored.DownloadSource == "steam" && restored.DlWsTs == 1767268700 && restored.VersionTs == 1767268800 &&
                  restored.MapName == "ze_isolation" && !restored.InfoBacked,
                "workshop isolation: restart restores metadata, favorite and Workshop kind");
            if (restored is not null)
            {
                Equal(CoreLib.StatusOf(restored), "ok", "workshop isolation: downloaded Workshop map is not shown as local game map");
            }
        }
    }

    /// <summary>
    /// Проверяет миграцию старых разрозненных cache-файлов в niceslop_info_&lt;id&gt; и index.json.
    /// Старые файлы должны исчезнуть только после успешного переноса.
    /// </summary>
    private static void TestLegacyStorageMigration(string tempRoot)
    {
        string home = Path.Combine(tempRoot, "home-legacy");
        var paths = RuntimePaths.Discover(home);
        Directory.CreateDirectory(paths.MapsDir);
        string ws = Path.Combine(tempRoot, "legacy-workshop");
        string folder = Path.Combine(ws, "3070290043");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "ze_legacy.vpk"),
            BuildVpk(("maps", "ze_legacy", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        File.WriteAllText(paths.Config,
            "{\"path\":{\"x\":1},\"general\":{\"mode_filter\":\"BHOP\",\"language\":\"ru\"},\"paths\":{\"workshop_path\":" +
            JsonSerializer.Serialize(ws) + "},\"maps\":{\"999\":{\"title\":\"Old embedded\",\"mode\":\"KZ\",\"favorite\":true}}}");
        Directory.CreateDirectory(paths.Cache);
        File.WriteAllText(paths.CacheMaps,
            "{\"3070290043\":{\"title\":\"Old Title\",\"mode\":\"COOP\",\"author\":\"Old Author\",\"favorite\":true,\"tags\":\"coop\"}," +
            "\"777\":{\"title\":\"Coop Map\",\"mode\":\"COOP\",\"author\":\"Team\"}," +
            "\"888\":{\"title\":\"KZ Legacy\",\"mode\":\"KZ\",\"author\":\"Runner\"}}");
        File.WriteAllText(paths.CacheAuthors,
            "{\"people\":{\"3070290043\":{\"author\":\"Nick\",\"co\":[\"Co1\"],\"ts\":1760000000}}," +
            "\"profiles\":{\"76561198000000001\":\"NickProfile\"}}");
        File.WriteAllText(paths.CacheCloud,
            "{\"3070290043\":{\"source\":\"steam\",\"name\":\"ze_legacy\",\"url\":\"https://example.org/x\",\"mode\":\"MG\",\"size\":123}}");
        File.WriteAllText(Path.Combine(paths.Cache, "catalog_steam.json"),
            "{\"3070290043\":{\"source\":\"steam\",\"name\":\"ze_legacy\",\"url\":\"https://example.org/x\",\"mode\":\"KZ\"}}");
        File.WriteAllText(Path.Combine(paths.Cache, "catalog_web.json"), "{}");
        var record = CoreLib.InspectFolder(folder, "3070290043", force: true);
        var localDoc = new JsonObject
        {
            ["root"] = Storage.NormalizeRoot(ws),
            ["items"] = new JsonObject
            {
                ["3070290043"] = JsonSerializer.SerializeToNode(record, new JsonSerializerOptions { WriteIndented = false }),
            },
        };
        File.WriteAllText(paths.CacheLocal, localDoc.ToJsonString());
        // Старый документ профиля без игры в имени: должен переехать в niceslop_info_css_ze_old.
        File.WriteAllText(Path.Combine(paths.MapsDir, "niceslop_info_ze_old"),
            "{\"id\":\"css:ze_old\",\"game\":\"css\",\"title\":\"Old CSS\",\"favorite\":true,\"builtin\":false,\"info_version\":1}");

        var state = Storage.LoadState(paths);
        Check(state.Config.ModeFilter == "KZ_BHOP", "legacy migration: mode_filter BHOP becomes KZ_BHOP");
        Check(state.Maps.TryGetValue("3070290043", out var wsMap) && wsMap.Title == "Old Title" && wsMap.Favorite &&
              wsMap.Author == "Old Author" && wsMap.Mode == "ZE",
            "legacy migration: maps.json metadata applied and local VPK mode recomputed");
        Check(state.Maps.TryGetValue("777", out var coopMap) && coopMap.Mode == "MG_COOP",
            "legacy migration: old COOP mode becomes MG_COOP");
        Check(state.Maps.TryGetValue("888", out var kzMap) && kzMap.Mode == "KZ_BHOP", "legacy migration: map mode KZ becomes KZ_BHOP");
        Check(!state.Maps.ContainsKey("999"), "legacy migration: cache maps.json takes priority over embedded settings maps");
        Check(wsMap is not null && wsMap.Cloud is not null && wsMap.Cloud.Mode == "MG_COOP" && wsMap.Cloud.Source == "steam",
            "legacy migration: cloud entry from cloud.json with legacy MG mode -> MG_COOP");
        Check(state.People.TryGetValue("3070290043", out var person) && person.Author == "Nick" && person.Co.SequenceEqual(new[] { "Co1" }) &&
              state.Profiles.GetValueOrDefault("76561198000000001") == "NickProfile", "legacy migration: authors.json");
        Check(state.SourceCatalogs.TryGetValue("steam", out var steamCatalog) && steamCatalog.ContainsKey("3070290043") &&
              steamCatalog["3070290043"].Mode == "KZ_BHOP", "legacy migration: catalog_steam.json legacy mode");
        Check(state.LocalCache.ContainsKey("3070290043") && wsMap is not null && wsMap.Installed, "legacy migration: local_scan.json applied");
        Check(state.Maps.TryGetValue("css:ze_old", out var cssOld) && cssOld.Favorite, "legacy migration: old profile info name loaded");
        string canonicalOld = GameMapLibrary.InfoStoragePath("css:ze_old", paths.Base);
        Check(File.Exists(canonicalOld) && File.Exists(paths.Index), "legacy migration: canonical files written");
        Check(!File.Exists(paths.CacheMaps) && !File.Exists(paths.CacheAuthors) && !File.Exists(paths.CacheCloud) &&
              !File.Exists(paths.CacheLocal) && !File.Exists(Path.Combine(paths.Cache, "catalog_steam.json")) &&
              !File.Exists(Path.Combine(paths.Cache, "catalog_web.json")),
            "legacy migration: old cache files deleted after successful transfer");
        Check(!File.Exists(Path.Combine(paths.MapsDir, "niceslop_info_ze_old")), "legacy migration: old profile info filename removed");
        Check(File.ReadAllText(canonicalOld).Contains("\"favorite\": true") && File.ReadAllText(canonicalOld).Contains("\"title\": \"Old CSS\""),
            "legacy migration: favorite and title preserved in new profile document");
        Check(File.ReadAllText(paths.Index).Contains("\"vpk_probes\""), "legacy migration: index has VPK cache section");
        var second = Storage.LoadState(paths);
        Check(second.Maps.TryGetValue("3070290043", out var secondMap) && secondMap.Title == "Old Title" && secondMap.Favorite &&
              second.Config.ModeFilter == "KZ_BHOP" && second.LoadIssues.Count == 0,
            "legacy migration: second load reads only canonical files");

        // Вторая ситуация: старые метаданные лежат только внутри settings.json, cache-файлов нет.
        string embeddedHome = Path.Combine(tempRoot, "home-legacy-embedded");
        var embeddedPaths = RuntimePaths.Discover(embeddedHome);
        Directory.CreateDirectory(embeddedPaths.Cache);
        File.WriteAllText(embeddedPaths.Config,
            "{\"general\":{\"mode_filter\":\"COOP\",\"language\":\"ru\"},\"maps\":{\"999\":{\"title\":\"Old embedded\",\"mode\":\"KZ\",\"favorite\":true}}," +
            "\"people\":{\"999\":{\"author\":\"Embedded Author\",\"ts\":1}},\"profiles\":{\"1\":\"Embedded Profile\"}," +
            "\"cloud\":{\"999\":{\"source\":\"web\",\"title\":\"Old embedded\",\"mode\":\"coop\",\"url\":\"https://example.org/999.zip\"}}}");
        var embedded = Storage.LoadState(embeddedPaths);
        Check(embedded.Config.ModeFilter == "MG_COOP", "legacy embedded settings: COOP filter migrated to MG_COOP");
        Check(embedded.Maps.TryGetValue("999", out var embeddedMap) && embeddedMap.Title == "Old embedded" && embeddedMap.Favorite &&
              embeddedMap.Mode == "KZ_BHOP", "legacy embedded settings: maps and KZ mode migrated");
        Check(embeddedMap?.Cloud is not null && embeddedMap.Cloud.Mode == "MG_COOP" &&
              embedded.People.GetValueOrDefault("999")?.Author == "Embedded Author" &&
              embedded.Profiles.GetValueOrDefault("1") == "Embedded Profile",
            "legacy embedded settings: cloud, authors and profiles migrated");
        Check(File.Exists(embeddedPaths.Index) && File.Exists(GameMapLibrary.InfoStoragePath("999", embeddedPaths.Base)) &&
              File.ReadAllText(GameMapLibrary.InfoStoragePath("999", embeddedPaths.Base)).Contains("Old embedded"),
            "legacy embedded settings: canonical index and map document written");
    }

    private static void TestQueue()
    {
        var queue = new DownloadQueue();
        var first = queue.Add("123456", "Map", "web", "download");
        Check(first is not null && first.Qid == 1 && first.Status == DownloadStatus.Waiting, "queue add");
        Check(queue.Add("123456", "Map", "web") is null, "queue dedupe pending");
        Check(queue.HasPending("123456") && queue.PendingIds().SequenceEqual(new[] { "123456" }), "queue pending ids");
        queue.MarkDownloading(first!.Qid);
        Equal(queue.Get(first.Qid)!.Status, DownloadStatus.Downloading, "queue mark downloading");
        Equal(queue.Cancel(first.Qid), "requested", "queue cancel downloading returns requested");
        Check(first.CancelRequested && first.CancelSource.IsCancellationRequested, "queue cancel token");
        queue.MarkCancelled(first.Qid, "cancelled");
        Equal(queue.Get(first.Qid)!.Status, DownloadStatus.Cancelled, "queue mark cancelled");
        var second = queue.Add("123456", "Map again", "yandex");
        Check(second is not null && second.Qid == 2, "queue re-add after terminal");
        queue.UpdateProgress(second!.Qid, 10, 20, 5);
        Equal(queue.Get(second.Qid)!.Done, 10.0, "queue update progress");
        queue.MarkDone(second.Qid);
        Check(queue.Cancel(second.Qid) == "removed", "queue cancel terminal removes");
        queue.Add("111111");
        var counts = queue.Counts();
        Check(counts.Waiting == 1 && counts.Total == 2, "queue counts");
        Check(queue.CancelAll().SequenceEqual(new[] { "cancelled" }), "queue cancel all waiting");
        Equal(queue.ClearFinished(), 2, "queue clear finished");
        Equal(queue.Count, 0, "queue empty after clear");
    }

    private static void TestLaunch()
    {
        var command = CoreLib.BuildLaunchCommand(@"C:\Steam\steam.exe", "3070290043", "ze_test_v1");
        Check(command.SequenceEqual(new[]
        {
            @"C:\Steam\steam.exe", "-applaunch", "730", "-insecure", "+map_workshop", "3070290043", "ze_test_v1",
        }), "launch command");
        Throws<ArgumentException>(() => CoreLib.BuildLaunchCommand(@"C:\Steam\steam.exe", "123", "bad name;calc"),
            "launch rejects bad map name");
        Check(CoreLib.IsValidMapName("ze_test-v1.2"), "valid map name");
        Check(!CoreLib.IsValidMapName("ze test"), "invalid map name");

        // Защита от повторного запуска: при уже работающей игре Process.Start не вызывается.
        int startedCalls = 0;
        ProcessStartInfo? captured = null;
        var blocked = LaunchGuard.Start(
            MapGames.Cs2, command, @"C:\Steam",
            probe: _ => ProcessProbeResult.RunningProcess(13908),
            onRunning: _ => false,
            start: info => { startedCalls++; captured = info; });
        Equal(blocked.Status, LaunchOutcomeStatus.AlreadyRunningCancelled, "launch guard: running CS2 blocks launch");
        Equal(startedCalls, 0, "launch guard: running CS2 never calls Process.Start");
        Check(captured is null, "launch guard: no ProcessStartInfo passed while CS2 is running");
        // Проверка вызывается ДО старта; при нескольких нажатиях "Повторить" команда так и не уходит.
        int probes = 0;
        var blockedRetry = LaunchGuard.Start(
            MapGames.Cs2, command, @"C:\Steam",
            probe: _ => { probes++; return ProcessProbeResult.RunningProcess(1); },
            onRunning: _ => probes < 2,
            start: _ => startedCalls++);
        Equal(blockedRetry.Status, LaunchOutcomeStatus.AlreadyRunningCancelled, "launch guard: repeated check still blocks");
        Check(probes == 2 && startedCalls == 0, "launch guard: probe repeated, Process.Start still not called");
        var unknown = LaunchGuard.Start(
            MapGames.Cs2, command, @"C:\Steam",
            probe: _ => ProcessProbeResult.Unknown("tasklist failed"),
            onRunning: _ => true,
            start: _ => startedCalls++);
        Equal(unknown.Status, LaunchOutcomeStatus.ProbeFailed, "launch guard: unknown process state blocks launch");
        Check(startedCalls == 0 && unknown.Error.Contains("tasklist failed"), "launch guard: uncertainty never sends Steam command");
        // Свободная игра: команда Steam с -insecure до +map передаётся один раз.
        var allowed = LaunchGuard.Start(
            MapGames.Cs2, command, @"C:\Steam",
            probe: _ => ProcessProbeResult.NotRunning(),
            onRunning: _ => false,
            start: info => { startedCalls++; captured = info; });
        Equal(allowed.Status, LaunchOutcomeStatus.Started, "launch guard: not running game starts");
        Check(startedCalls == 1 && captured is not null && captured.FileName.EndsWith("steam.exe", StringComparison.OrdinalIgnoreCase) &&
              captured.ArgumentList.Contains("-insecure") && captured.ArgumentList.Contains("+map_workshop"),
            "launch guard: Process.Start receives only Steam with -insecure");
        if (captured is not null)
        {
            int insecure = IndexOf(captured.ArgumentList, "-insecure");
            int map = IndexOf(captured.ArgumentList, "+map_workshop");
            Check(insecure >= 0 && map > insecure, "launch guard: -insecure precedes +map_workshop");
        }
        // CSS и CS:GO также идут только через Steam; команда без -insecure отклоняется до проверки процесса.
        bool probed = false;
        int cssStarted = 0;
        string steam = @"C:\Steam\steam.exe";
        var insecureMissing = new[] { steam, "-applaunch", "240", "-console", "+map", "ze_core" };
        var invalid = LaunchGuard.Start(MapGames.Css, insecureMissing, @"C:\Steam",
            probe: _ => { probed = true; return ProcessProbeResult.NotRunning(); },
            onRunning: _ => true, start: _ => cssStarted++);
        Equal(invalid.Status, LaunchOutcomeStatus.Invalid, "launch guard: refuses command without -insecure");
        Check(!probed && cssStarted == 0 && invalid.Error.Contains("-insecure"), "launch guard: invalid command never probes or starts");
        var cssGood = GameMapLibrary.BuildLaunchCommand(new GameMapFolder { Game = MapGames.Css }, MapGames.Css, steam, "ze_core");
        var cssAllowed = LaunchGuard.Start(MapGames.Css, cssGood, @"C:\Steam",
            probe: game => { probed = game == MapGames.Css; return ProcessProbeResult.NotRunning(); },
            onRunning: _ => false, start: _ => cssStarted++);
        Equal(cssAllowed.Status, LaunchOutcomeStatus.Started, "launch guard: CSS Steam launch allowed when not running");
        Check(probed && cssStarted == 1, "launch guard: CSS probes css process then starts Steam");
        var cssRunning = LaunchGuard.Start(MapGames.Css, cssGood, @"C:\Steam",
            probe: _ => ProcessProbeResult.RunningProcess(77), onRunning: _ => false, start: _ => cssStarted++);
        Check(cssRunning.Status == LaunchOutcomeStatus.AlreadyRunningCancelled && cssStarted == 1,
            "launch guard: already running CSS sends no repeated Steam command");
        var csgoGood = GameMapLibrary.BuildLaunchCommand(new GameMapFolder { Game = MapGames.Csgo }, MapGames.Csgo, steam, "surf_x");
        var csgoRunning = LaunchGuard.Start(MapGames.Csgo, csgoGood, @"C:\Steam",
            probe: _ => ProcessProbeResult.RunningProcess(88), onRunning: _ => false, start: _ => cssStarted++);
        Check(csgoRunning.Status == LaunchOutcomeStatus.AlreadyRunningCancelled && cssStarted == 1,
            "launch guard: already running CS:GO sends no repeated Steam command");
        Check(MapGames.AppId(MapGames.Css) == "240" && MapGames.AppId(MapGames.Csgo) == "4465480" && MapGames.AppId(MapGames.Cs2) == "730",
            "launch guard: separate Steam App IDs 240, 4465480, 730");
        Check(MapGames.ProcessNames(MapGames.Css).Contains("hl2.exe") && MapGames.ProcessNames(MapGames.Csgo).Contains("csgo.exe") &&
              MapGames.ProcessNames(MapGames.Cs2).Contains("cs2.exe"), "launch guard: process names for all three games");
        // Реальный .NET- и tasklist-опрос процессов: собственный процесс обязан находиться, выдуманный - нет.
        string selfName = Path.GetFileName(Environment.ProcessPath ?? "");
        if (selfName.Length > 0)
        {
            var self = LaunchGuard.ProbeProcess(selfName);
            Check(self.Known && self.Running, "launch guard: real process probe finds test process " + selfName);
        }
        var nobody = LaunchGuard.ProbeProcess("niceslop_no_such_process_9f3a.exe");
        Check(nobody.Known && !nobody.Running, "launch guard: real process probe reports absent process as not running");
    }

    private static int IndexOf(IList<string> items, string value)
    {
        for (int index = 0; index < items.Count; index++)
        {
            if (string.Equals(items[index], value, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }
        return -1;
    }

    private static void TestLogBook(string tempRoot)
    {
        string home = Path.Combine(tempRoot, "home-log");
        var paths = RuntimePaths.Discover(home);
        string path = LogBook.LogPath(paths, new DateTime(2026, 12, 24));
        Check(Path.GetFileName(path) == "niceslop_2026-12-24.log", "log file name");
        LogBook.AppendLine(path, "first line");
        LogBook.AppendLine(path, "second line");
        var history = LogBook.LoadHistory(paths);
        Check(history.Contains("first line") && history.Contains("second line"), "log append and history");
    }

    /// <summary>Проверяет новые строки локализации, форматирование справки и шрифты темы.</summary>
    private static void TestTypographyAndQueueText()
    {
        // Во всех текстах проекта, локализациях и встроенных документах не должно остаться
        // запрещённой типографики: только прямые кавычки и обычный дефис.
        char[] forbidden =
        [
            '\u2010', '\u2011', '\u2012', '\u2013', '\u2014', '\u2015', '\u2212',
            '\u2018', '\u2019', '\u201A', '\u201B',
            '\u201C', '\u201D', '\u201E', '\u201F',
            '\u00AB', '\u00BB',
        ];
        string root = FindWorkspaceRoot();
        string separator = Path.DirectorySeparatorChar.ToString();
        var checkedFiles = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path =>
            {
                string full = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
                foreach (string skipped in new[] { "bin", "obj", "_work", ".git" })
                {
                    if (full.Contains(separator + skipped + separator, StringComparison.OrdinalIgnoreCase) ||
                        full.EndsWith(separator + skipped, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
                string extension = Path.GetExtension(path).ToLowerInvariant();
                return extension is ".cs" or ".csproj" or ".json" or ".md" or ".txt" or ".html" or
                           ".mjs" or ".manifest" or ".ps1" or ".xml" or ".license" or "" ||
                       string.Equals(Path.GetFileName(path), ".gitignore", StringComparison.OrdinalIgnoreCase);
            })
            .ToList();
        int bad = checkedFiles.Count(path => File.ReadAllText(path).IndexOfAny(forbidden) >= 0);
        Equal(bad, 0, "typography: only straight quotes and ordinary hyphen in all project texts");
        foreach (var code in new[] { "ru", "en" })
        {
            var keys = new[] { "queue_summary", "cs2", "launch_cs2_text", "map_file" };
            Check(keys.All(key => Languages.Tr(code, key).IndexOfAny(forbidden) < 0), "typography: localized UI clean (" + code + ")");
        }
        Equal(Languages.Tr("ru", "queue_summary"),
        "Ожидают: {waiting} · Загружается: {downloading} · Завершено: {done} · Ошибки: {errors} · Отменено: {cancelled}",
            "queue: unified Russian summary wording");
        Check(Languages.Tr("ru", "launch_cs2_text").Contains("\"Повторить\"") &&
              !Languages.Tr("ru", "launch_cs2_text").Contains("\"Повтор\""),
            "dialogs: CS2 text uses Повторить like the button");
        Check(Languages.Tr("ru", "cs2").Contains("\"Повторить\"") &&
              !Languages.Tr("ru", "cs2").Contains("\"Повтор\""),
            "dialogs: CS2 lock text uses Повторить like the button");
        Equal(Languages.Tr("ru", "map_file"), "Расположение файла", "details: unified file location label");
    }

    private static void TestLocalizationAndTheme()
    {
        var builtin = Languages.BuiltinRegistry();
        Languages.SetActiveRegistry(builtin);
        try
        {
            Equal(Languages.Tr("ru", "find"), "Автопоиск", "locale: find renamed to auto search");
            Equal(Languages.Tr("ru", "settings_done"), "Закрыть", "locale: settings done renamed to close");
            Equal(Languages.Tr("ru", "delete_all"), "Удалить все карты", "locale: delete all maps");
            Equal(Languages.Tr("ru", "section_interface"), "Язык и расположение хранения",
                "locale: language and storage heading");
            string note = Languages.Tr("ru", "settings_note");
            Check(note.Contains("Окно можно закрыть в любой момент.") && !note.Contains("не обидятся"),
                "locale: settings note without joke");
            Check(Languages.Tr("en", "settings_done") == "Close" && Languages.Tr("en", "delete_all") == "Delete all maps",
                "locale: english settings renames");
            foreach (var code in new[] { "ru", "en" })
            {
                string guide = Languages.Tr(code, "help_guide_text");
                Check(guide.Contains("\n\n1. ") && guide.Contains("\n\n2. ") && guide.Contains("\n\n7. ") &&
                      guide.Contains("readme.md"),
                    "locale: guide items separated by blank lines (" + code + ")");
                string about = Languages.Tr(code, "about_text");
                Check(about.Contains("\n\n") && !about.Contains("выкованный") && !about.Contains("forged in the crucible"),
                    "locale: about formatted and without forged phrase (" + code + ")");
                Check(about.Contains("\n\n- ") && (about.Contains("\n\nАВТОР") || about.Contains("\n\nAUTHOR")),
                    "locale: about bullets separated (" + code + ")");
                string license = Languages.Tr(code, "license_text");
                Check(license.Contains("\n\n-\n") || license.Contains("\n\n- "), "locale: license bullets formatted (" + code + ")");
            }
            Check(!Languages.Tr("ru", "about_text").Contains("уставшей нейронки") &&
                  !Languages.Tr("en", "about_text").Contains("tired neural network"), "locale: about phrase removed");
            Check(Languages.Tr("ru", "st_missing") == "Не установлена" &&
                  Languages.Tr("ru", "st_unverified") == "Не проверена",
                "locale: unified missing/unverified statuses");
            Check(Languages.Tr("ru", "sources_title") == "ИСТОЧНИКИ" && Languages.Tr("en", "sources_title") == "SOURCES",
                "locale: sources section title");
            Check(Languages.Tr("ru", "source_short_steam") == "Коллекция Steam" &&
                  Languages.Tr("ru", "source_short_web") == "Веб-каталог" &&
                  Languages.Tr("ru", "source_short_yandex") == "Яндекс.Диск", "locale: short source names");
            foreach (var key in new[]
                     {
                         "log_help_close", "log_web_help_close", "log_log_open", "log_log_close", "log_queue_open",
                         "log_queue_close", "log_detail_close", "log_groups_open", "log_groups_close",
                         "queue_line_id", "queue_line_state", "queue_line_source", "path_add_btn", "path_remove_btn",
                         "path_hint",
                     })
            {
                Check(Languages.Tr("ru", key) != key && Languages.Tr("en", key) != key, "locale: new key " + key);
            }
            Check(Languages.Tr("ru", "path_hint").Contains("SteamLibrary") &&
                  Languages.Tr("en", "path_hint").Contains("SteamLibrary") &&
                  Languages.Tr("ru", "path_hint").Contains("steamapps") &&
                  Languages.Tr("en", "path_hint").Contains("steamapps"),
                "locale: path hint explains Steam/SteamLibrary and steamapps");
        }
        finally
        {
            Languages.SetActiveRegistry(null);
        }
        Equal(Theme.Body.Style, FontStyle.Regular, "theme: body font regular");
        Equal(Theme.Title.Style, FontStyle.Regular, "theme: title font regular");
        Equal(Theme.Button.Style, FontStyle.Regular, "theme: button font regular");
        Equal(Theme.Small.Style, FontStyle.Regular, "theme: small font regular");
        Check(Theme.Body.Size <= 9f, "theme: body font size not inflated");
        string originalTheme = Theme.Current;
        try
        {
            Theme.Apply("light");
            Check(Theme.IsLight && Theme.Current == "light" && Theme.Bg.R > 180,
                "theme: light palette applied");
            Theme.Apply("newyear");
            Check(Theme.SnowEnabled && Theme.Current == "newyear" && !Theme.IsLight,
                "theme: newyear palette enables snow");
            Theme.Apply("dark");
            Check(!Theme.IsLight && !Theme.SnowEnabled && Theme.Current == "dark",
                "theme: dark palette restored");
        }
        finally
        {
            Theme.Apply(originalTheme);
        }
        using var label = Theme.Label("Обычный текст");
        Equal(label.Font.Style, FontStyle.Regular, "theme: ordinary label regular weight");
        var box = Theme.CheckBox("Флажок", true, Theme.Head);
        Check(box is DarkCheckBox && box.Checked && box.BackColor == Theme.Head && box.Font.Style == FontStyle.Regular,
            "theme: custom dark checkbox created checked and regular");
        box.Dispose();
        Equal(LogClassifier.Classify("[12:00:00] Ошибка: не удалось скачать"), LogLevel.Error, "log classify error");
        Equal(LogClassifier.Classify("[12:00:00] Steam: пауза 12 с"), LogLevel.Warn, "log classify warn");
        Equal(LogClassifier.Classify("[12:00:00] Открыты настройки"), LogLevel.Info, "log classify info");
        Check(DarkLogView.ColorFor(LogLevel.Error) == Theme.Zm && DarkLogView.ColorFor(LogLevel.Warn) == Theme.Upd &&
              DarkLogView.ColorFor(LogLevel.Info) == Theme.Text, "log view colors: red orange normal");
    }

    /// <summary>Проверяет, что отложенная отмена не держит замок очереди и не блокирует вызывающего.</summary>
    private static void TestQueueDeferredCancel()
    {
        var queue = new DownloadQueue();
        var entry = queue.Add("777777", "Slow map", "web");
        Check(entry is not null, "deferred cancel: entry added");
        if (entry is null)
        {
            return;
        }
        queue.MarkDownloading(entry.Qid);
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        // Регистрируем "тяжёлый" обработчик токена, имитирующий остановку SteamCMD.
        using var registration = entry.CancelSource.Token.Register(() =>
        {
            started.Set();
            release.Wait(4000);
        });
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string action = queue.CancelDeferred(entry.Qid);
        long callMs = watch.ElapsedMilliseconds;
        Equal(action, "requested", "deferred cancel: active entry returns requested");
        Check(callMs < 300, "deferred cancel: returns to UI immediately (" + callMs + " ms)");
        Check(started.Wait(2000), "deferred cancel: token signalled on background thread");
        watch.Restart();
        var updated = queue.UpdateProgress(entry.Qid, 1, 2, 3);
        Check(updated is not null && watch.ElapsedMilliseconds < 300, "deferred cancel: queue lock is free during callback");
        Check(entry.CancelRequested, "deferred cancel: cancel requested flag set");
        release.Set();
        queue.MarkCancelled(entry.Qid, "cancelled");
        Equal(queue.Get(entry.Qid)!.Status, DownloadStatus.Cancelled, "deferred cancel: worker marks cancelled");
        // Ожидающая запись отменяется сразу, без запуска обработчиков.
        var waiting = queue.Add("777778", "Waiting map", "web");
        if (waiting is not null)
        {
            Equal(queue.CancelDeferred(waiting.Qid), "cancelled", "deferred cancel: waiting entry cancels immediately");
            Equal(queue.Get(waiting.Qid)!.Status, DownloadStatus.Cancelled, "deferred cancel: waiting status cancelled");
        }
    }

    /// <summary>Проверяет сохранение и загрузку каталогов по каждому источнику отдельно.</summary>
    private static void TestSourceCatalogs(string tempRoot)
    {
        string home = Path.Combine(tempRoot, "home-sources");
        var paths = RuntimePaths.Discover(home);
        var state = Storage.LoadState(paths);
        var web = new Dictionary<string, CloudEntry>
        {
            ["9000000001"] = new() { Source = "web", Url = "https://example.org/9000000001.zip", Name = "9000000001.zip", Title = "Web map", Mode = "ZE" },
        };
        var yandex = new Dictionary<string, CloudEntry>
        {
            ["9000000002"] = new() { Source = "yandex", Path = "/9000000002.zip", Name = "9000000002.zip", Title = "Yandex map", Mode = "ZM" },
        };
        state.SourceCatalogs["web"] = web;
        state.SourceCatalogs["yandex"] = yandex;
        state.Cloud["9000000002"] = yandex["9000000002"];
        Check(Storage.SaveSnapshot(paths, state.ToSnapshot()), "source catalogs: snapshot saved");
        Check(File.Exists(paths.Index) && !File.Exists(Path.Combine(paths.Cache, "catalog_web.json")) &&
              !File.Exists(Path.Combine(paths.Cache, "catalog_yandex.json")) &&
              !File.Exists(Path.Combine(paths.Cache, "catalog_steam.json")),
            "source catalogs: stored in single index instead of per-source cache files");
        var loaded = Storage.LoadState(paths);
        Check(loaded.SourceCatalogs.TryGetValue("web", out var webLoaded) && webLoaded.ContainsKey("9000000001") &&
              webLoaded["9000000001"].Source == "web", "source catalogs: web roundtrip");
        Check(loaded.SourceCatalogs.TryGetValue("yandex", out var yandexLoaded) && yandexLoaded.ContainsKey("9000000002") &&
              yandexLoaded["9000000002"].Source == "yandex", "source catalogs: yandex roundtrip");
        Check(loaded.SourceCatalogs.TryGetValue("steam", out var steamLoaded) && steamLoaded.Count == 0,
            "source catalogs: empty steam catalog loaded");
    }

    /// <summary>Проверяет, что справка получает настоящие переводы строк для многострочного поля.</summary>
    private static void TestDarkReaderNewlines()
    {
        using var reader = new DarkReader("первая\nвторая\r\nтретья\n\nчетвёртая",
            new Font("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Point));
        var inner = reader.Controls.OfType<TextBox>().FirstOrDefault();
        Check(inner is not null, "dark reader: inner text box exists");
        if (inner is not null)
        {
            Check(inner.Text.Contains(Environment.NewLine + "вторая" + Environment.NewLine + "третья") &&
                  !inner.Text.Replace(Environment.NewLine, "").Contains('\n'),
                "dark reader: LF normalized to CRLF");
            Equal(inner.Lines.Length, 5, "dark reader: paragraphs on separate lines");
        }
        reader.AppendLine("пятая");
        Check(inner is not null && inner.Lines.Length == 6, "dark reader: append line keeps line breaks");
    }

    /// <summary>Регрессии v1.1.6: версии архивов, документы, icons, тексты, эмодзи и RTF журнала.</summary>
    private static void TestV116Fixes()
    {
        string root = Path.Combine(_scratch, "v116-fixes");
        Directory.CreateDirectory(root);

        // Реальный случай ze_Dark_Souls: старый архив Yandex с почти тем же размером VPK.
        var oldArchive = new MapInfo
        {
            Id = "3387284574", Installed = true, HasVpk = true, DownloadSource = "yandex",
            DlWsTs = 1798045835L, WsUpdated = 1798045835L, WsSize = 1207657466L,
            LocalSize = 1207769328L, VpkSize = 1207768990L, LocalTs = 1797683984L,
            VersionTs = 1798010994L, LocalSrc = "publish_data.txt",
        };
        Equal(CoreLib.StatusOf(oldArchive), "update",
            "archive version: old Yandex build with near-equal size is outdated despite legacy dl_ws_ts");
        var oldWeb = new MapInfo
        {
            Id = "3387284575", Installed = true, HasVpk = true, DownloadSource = "web",
            DlWsTs = 1798045835L, WsUpdated = 1798045835L, WsSize = 1207657466L,
            LocalSize = 1207769328L, VpkSize = 1207768990L, LocalTs = 1797683984L,
            VersionTs = 1798010994L, LocalSrc = "publish_data.txt",
        };
        Equal(CoreLib.StatusOf(oldWeb), "update", "archive version: old web-catalog build is outdated too");
        var record = new LocalRecord
        {
            Pid = "3387284574", HasVpk = true, DownloadSource = "yandex",
            DlWsTs = 1798045835L,
            LocalTs = 1797683984L, VersionTs = 1798010994L, LocalSrc = "publish_data.txt",
            Size = 1207769328L, VpkSize = 1207768990L, VpkName = "3387284574_dir.vpk",
        };
        var scanned = CoreLib.NewMap("3387284574");
        CoreLib.ApplyLocalRecord(scanned, record);
        scanned.WsUpdated = 1798045835L;
        scanned.WsSize = 1207657466L;
        Check(scanned.DlWsTs is null, "archive version: legacy Yandex dl_ws_ts cleared when local scan is applied");
        Equal(CoreLib.StatusOf(scanned), "update", "archive version: outdated status after applying local scan record");
        var currentArchive = new MapInfo
        {
            Id = "3387284576", Installed = true, HasVpk = true, DownloadSource = "yandex",
            DlWsTs = null, WsUpdated = 1798045835L, WsSize = 1207657466L,
            LocalSize = 1207769328L, VpkSize = 1207768990L, LocalTs = 1798045825L,
            VersionTs = 1798045825L, LocalSrc = "download marker",
        };
        Equal(CoreLib.StatusOf(currentArchive), "ok", "archive version: fresh Yandex archive stays current");
        var steamInstalled = new MapInfo
        {
            Id = "3387284577", Installed = true, HasVpk = true, DownloadSource = "steam",
            DlWsTs = 1798045835L, WsUpdated = 1798045835L, WsSize = 1207657466L,
            LocalSize = 1207769328L, VpkSize = 1207768990L, LocalTs = 1797683984L,
            VersionTs = 1797683984L, LocalSrc = "publish_data.txt",
        };
        Equal(CoreLib.StatusOf(steamInstalled), "ok", "archive version: trusted SteamCMD download stamp still means current");

        // Метаданные архивной загрузки больше не получают ложную дату Workshop.
        var paths = RuntimePaths.Discover(Path.Combine(root, "profile"));
        string mapFolder = Path.Combine(root, "3387284574");
        Directory.CreateDirectory(mapFolder);
        File.WriteAllBytes(Path.Combine(mapFolder, "ze_dark_souls.vpk"),
            BuildVpk(("maps", "ze_dark_souls", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        var marker = Storage.WriteDownloadMarker(paths, mapFolder, "3387284574", 1798010994L, 1798045835L,
            "ze_dark_souls", "https://disk.yandex.ru/d/example", "yandex", "3387284574.zip", 1798285701L);
        Check(marker.DlWsTs is null && marker.VersionTs == 1798010994L && marker.DownloadSource == "yandex",
            "archive version: Yandex download marker stores archive date, not current Workshop stamp");
        string canonical = GameMapLibrary.InfoStoragePath("3387284574", paths.Base);
        var node = JsonNode.Parse(File.ReadAllText(canonical, Encoding.UTF8))!.AsObject();
        node["dl_ws_ts"] = 1798045835L; // имитируем документ, созданный старой версией
        File.WriteAllText(canonical, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        var reloaded = Storage.LoadState(paths);
        Check(reloaded.Maps.TryGetValue("3387284574", out var sanitized) && sanitized.DlWsTs is null &&
              sanitized.DownloadSource == "yandex" && sanitized.VersionTs == 1798010994L,
            "archive version: legacy bogus dl_ws_ts sanitized when profile is loaded");
        var freshMark = Storage.WriteDownloadMarker(paths, mapFolder, "3387284578", 1798045825L, 1798045835L,
            "ze_dark_souls", "https://example.org/maps/3387284578.zip", "web", "3387284578.zip", 1798285701L);
        Check(freshMark.DlWsTs is null, "archive version: non-steam marker never stores Workshop stamp");
        var steamMark = Storage.WriteDownloadMarker(paths, mapFolder, "3387284579", 1798045835L, 1798045835L,
            "ze_dark_souls", "steam", "steam", null, 1798285701L);
        Check(steamMark.DlWsTs == 1798045835L, "archive version: SteamCMD marker keeps trusted Workshop stamp");

        // Папка icons больше не создаётся, пустая удаляется, непустая не трогается.
        string icons = Path.Combine(paths.Base, "icons");
        Check(!Directory.Exists(icons), "icons: runtime no longer creates unused icons folder");
        Directory.CreateDirectory(icons);
        RuntimePaths.Discover(paths.Base);
        Check(!Directory.Exists(icons), "icons: empty legacy icons folder removed on startup");
        Directory.CreateDirectory(icons);
        string sentinel = Path.Combine(icons, "user-file.txt");
        File.WriteAllText(sentinel, "keep");
        RuntimePaths.Discover(paths.Base);
        Check(Directory.Exists(icons) && File.Exists(sentinel), "icons: non-empty folder with user files is preserved");

        // Документы из папки хранения: свои файлы не затираются синхронизацией.
        string docsHome = Path.Combine(root, "custom-docs");
        var docsPaths = RuntimePaths.Discover(docsHome);
        var firstSync = Storage.SyncDocuments(docsPaths);
        Check(firstSync.Ok && firstSync.Updated.Contains("readme.md") && firstSync.Updated.Contains("credits.md") &&
              File.Exists(Path.Combine(docsHome, "license")), "docs: fresh profile receives embedded readme, credits, license");
        const string customReadme = "# Мой README\n\nSTORAGE MARKER\n";
        const string customCredits = "# Мои кредиты\n\nSTORAGE MARKER\n";
        File.WriteAllText(Path.Combine(docsHome, "readme.md"), customReadme, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(docsHome, "credits.md"), customCredits, new UTF8Encoding(false));
        var secondSync = Storage.SyncDocuments(docsPaths);
        Check(secondSync.Preserved.Contains("readme.md") && secondSync.Preserved.Contains("credits.md") &&
              !secondSync.Updated.Contains("readme.md") && !secondSync.Updated.Contains("credits.md"),
            "docs: user readme and credits in storage folder are preserved, not overwritten");
        Check(File.ReadAllText(Path.Combine(docsHome, "readme.md")) == customReadme &&
              File.ReadAllText(Path.Combine(docsHome, "credits.md")) == customCredits,
            "docs: preserved storage files keep exact user text");
        // Копию, которую когда-то записала сама программа, обновляем до новой встроенной.
        const string oldGenerated = "# NiceSlop: map manager\n\nстарая версия документа\n";
        File.WriteAllText(Path.Combine(docsHome, "readme.md"), oldGenerated, new UTF8Encoding(false));
        string oldGeneratedHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(oldGenerated)));
        var generatedHashes = (HashSet<string>)typeof(Storage)
            .GetField("GeneratedDocumentHashes", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        generatedHashes.Add(oldGeneratedHash);
        var thirdSync = Storage.SyncDocuments(docsPaths);
        Check(thirdSync.Updated.Contains("readme.md") && !thirdSync.Preserved.Contains("readme.md") &&
              File.ReadAllText(Path.Combine(docsHome, "readme.md")).Contains("v1.1.10") &&
              thirdSync.Preserved.Contains("credits.md") && File.ReadAllText(Path.Combine(docsHome, "credits.md")) == customCredits,
            "docs: copy generated by an older app version is updated, user-modified credits stays intact");

        // Тексты руководства и "О программе" по списку пользователя.
        Check(!Languages.Tr("ru", "about_text").Contains("уставшей нейронки") &&
              !Languages.Tr("en", "about_text").Contains("tired neural network"),
            "wording: tired-neural phrase removed from About in both languages");
        Equal(Languages.Tr("ru", "web_help_title"), "Как сделать веб-каталог", "wording: web guide title ru");
        Check(Languages.Tr("en", "web_help_title") == "How to make a web catalog", "wording: web guide title en");
        string ruWeb = Languages.Tr("ru", "web_help_text");
        string enWeb = Languages.Tr("en", "web_help_text");
        Check(ruWeb.StartsWith("КАК СДЕЛАТЬ ВЕБ-КАТАЛОГ", StringComparison.Ordinal) &&
              !ruWeb.Contains("ЕСЛИ УДОБНЕЕ ПРОГРАММИСТУ") && ruWeb.Contains("4. JSON (рекомендуемый способ)"),
            "wording: web guide heading and recommended JSON method ru");
        Check(enWeb.StartsWith("HOW TO MAKE A WEB CATALOG", StringComparison.Ordinal) &&
              !enWeb.Contains("SECOND METHOD") && !enWeb.Contains("IF PREFERRED") && enWeb.Contains("recommended method"),
            "wording: web guide heading and recommended JSON method en");
        Check(!ruWeb.Contains("ВТОРОЙ СПОСОБ") && !enWeb.Contains("SECOND METHOD:") &&
              !Languages.Tr("ru", "help_guide_text").Contains("Второй способ"),
            "wording: old second-method name removed from guides");
        Check(Languages.Tr("ru", "group_emoji_btn") == "Эмодзи" && Languages.Tr("en", "group_emoji_btn") == "Emoji" &&
              Languages.Tr("ru", "source_state_nolink").Length > 0 && Languages.Tr("en", "source_state_ok").Length > 0,
            "wording: new emoji button and per-source status keys exist ru/en");
        Check(!Languages.Tr("ru", "source_note").Contains("Выбери способ") &&
              Languages.Tr("ru", "update_all").IndexOf("выбранного источника", StringComparison.Ordinal) < 0 &&
              Languages.Tr("en", "update_all_note").IndexOf("selected source", StringComparison.Ordinal) < 0,
            "wording: source texts no longer describe choosing one download method");

        // Ровно десять предлагаемых эмодзи, включая лайк-палец вверх.
        var emojiField = typeof(InputDialog).GetField("SuggestedEmoji", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var suggested = emojiField?.GetValue(null) as string[];
        string[] expectedEmoji = { "🔥", "😍", "❤️", "👀", "👍", "💀", "🤡", "💩", "🎄", "✨" };
        Check(suggested is not null && suggested.SequenceEqual(expectedEmoji),
            "emoji: exactly ten suggested emoji in the requested order with thumbs-up like");
        Check(suggested is not null && suggested.All(item => EmojiText.IsEmojiElement(item) && EmojiText.ContainsEmoji(item)),
            "emoji: every suggestion is recognized as emoji for color rendering");
        var canonicalSmall = typeof(MainForm).GetMethod("CanonicalRenderSize",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(canonicalSmall is not null, "media: canonical render size helper exists");
        if (canonicalSmall is not null)
        {
            Equal((Size)canonicalSmall.Invoke(null, new object[] { 88, 64 })!, new Size(88, 64), "media cache: list thumbnail keeps exact size");
            Equal((Size)canonicalSmall.Invoke(null, new object[] { 211, 119 })!, new Size(256, 144), "media cache: grid tile is rounded to canonical bucket");
            Equal((Size)canonicalSmall.Invoke(null, new object[] { 448, 252 })!, new Size(448, 252), "media cache: canonical size is idempotent");
        }

        // Виртуальный журнал: тысячи строк открываются без RTF/RichEdit и прокручиваются.
        using (var logView = new DarkLogView(new Font("Consolas", 9.5f, FontStyle.Regular, GraphicsUnit.Point)))
        {
            logView.Size = new Size(820, 420);
            var many = new List<LogEntry>();
            for (int index = 0; index < 3500; index++)
            {
                many.Add(new LogEntry($"[12:00:00] Строка {index}: {{скобки}} \\ слэш и 🔥", index % 11 == 0
                    ? LogLevel.Error
                    : (index % 7 == 0 ? LogLevel.Warn : LogLevel.Info)));
            }
            var fillWatch = System.Diagnostics.Stopwatch.StartNew();
            logView.SetEntries(many);
            fillWatch.Stop();
            Check(logView.EntryCount == 3500 && fillWatch.ElapsedMilliseconds < 1500,
                $"log: virtual viewer accepts 3500 colored entries quickly ({fillWatch.ElapsedMilliseconds} ms)");
            Check(logView.ScrollOffset > 0, "log: virtual viewer opens at the newest entries");
            logView.ScrollToTop();
            Check(logView.ScrollOffset == 0, "log: virtual viewer scrolls to top without RichEdit");
            logView.ScrollToEnd();
            int endOffset = logView.ScrollOffset;
            logView.Append(new LogEntry("[12:00:01] Новая строка", LogLevel.Info));
            Check(logView.EntryCount == 3501 && logView.ScrollOffset >= endOffset,
                "log: appended line is kept and view follows the end");
        }
        // Регрессия v1.1.9: окно журнала создаётся скрытым до раскладки, его контрол
        // имеет ширину 0. Раньше SetEntries мерил все строки в этой ширине (сотни мс),
        // из-за чего первый показ журнала и запуск программы подвисали.
        using (var hiddenLog = new DarkLogView(new Font("Consolas", 9.5f, FontStyle.Regular, GraphicsUnit.Point)))
        {
            var many = new List<LogEntry>();
            for (int index = 0; index < 3500; index++)
            {
                many.Add(new LogEntry($"[12:00:00] Длинная строка журнала {index}: путь E:\\SteamLibrary\\steamapps\\workshop\\content\\730\\{index}", LogLevel.Info));
            }
            var hiddenWatch = System.Diagnostics.Stopwatch.StartNew();
            hiddenLog.SetEntries(many);
            hiddenWatch.Stop();
            Check(hiddenLog.EntryCount == 3500 && hiddenWatch.ElapsedMilliseconds < 150,
                $"log: filling a not-yet-laid-out journal is instant ({hiddenWatch.ElapsedMilliseconds} ms)");
            hiddenLog.Size = new Size(820, 420);
            hiddenLog.ScrollToEnd();
            Check(hiddenLog.ScrollOffset > 0 && hiddenLog.EntryCount == 3500,
                "log: pending entries stay intact and scroll to the end after the real size is known");
        }

        // v1.1.7: переименование окна загрузок и исправления английского перевода.
        Equal(Languages.Tr("ru", "queue_btn"), "Загрузки", "rename ru: queue button is Загрузки");
        Equal(Languages.Tr("ru", "queue_btn_count"), "Загрузки ({n})", "rename ru: queue counter");
        Equal(Languages.Tr("ru", "queue_title"), "Загрузки", "rename ru: queue window title");
        Equal(Languages.Tr("en", "queue_btn"), "Downloads", "rename en: queue button is Downloads");
        Equal(Languages.Tr("en", "queue_title"), "Downloads", "rename en: queue title is Downloads");
        Check(!Languages.Tr("ru", "queue_empty").Contains("Очередь") && !Languages.Tr("ru", "queue_summary").Contains("очереди") &&
              !Languages.Tr("ru", "log_queue_open").Contains("Очередь") && !Languages.Tr("ru", "queue_log_added").Contains("очередь"),
            "rename ru: user-visible queue strings no longer say Очередь");
        Check(Languages.Tr("en", "log_btn") == "Log" && Languages.Tr("en", "log_title") == "Log" &&
              !Languages.Tr("en", "help_guide_text").Contains("journal") &&
              Languages.Tr("en", "help_guide_text").Contains("check the log") &&
              Languages.Tr("en", "help_guide_text").Contains("Shots from VPK"),
            "english: one term Log and correct Shots from VPK tab");
        Check(!Languages.Tr("en", "launch_cs2_text").Contains("keep the game closed") &&
              Languages.Tr("en", "launch_cs2_text").Contains("abort the launch") &&
              !Languages.Tr("en", "launch_running_text").Contains("keep the game closed") &&
              Languages.Tr("en", "launch_running_text").Contains("abort the launch"),
            "english: cancel launch wording corrected in both running-game dialogs");
        Equal(Languages.Tr("en", "media_tab_shots"), "Shots from VPK · {n}", "english: VPK shots tab name");
        Check(Languages.Tr("en", "web_help_text").Contains("appear as cards") &&
              Languages.Tr("en", "web_help_text").Contains("doesn't work there either") &&
              !Languages.Tr("en", "web_help_text").Contains("Map tiles") && !Languages.Tr("en", "web_help_text").Contains("sad there"),
            "english: web catalog guide uses Cards and natural error wording");
        Check(Languages.Tr("en", "cs2").Contains("The cs2.exe process was detected.") &&
              Languages.Tr("en", "cs2").Contains("Press Retry to check again or Cancel to abort.") &&
              Languages.Tr("en", "id_dl_invalid").Contains("6-20 digit number") &&
              Languages.Tr("en", "cloud_ver") == "Cloud version" &&
              Languages.Tr("en", "refresh_one_meta") == "Refresh details" &&
              Languages.Tr("en", "favorites_empty").Contains("on the left") &&
              Languages.Tr("en", "no_path").Contains("Auto search or Browse") &&
              Languages.Tr("en", "map_groups_hint").Contains("You can have up to 10 groups.") &&
              Languages.Tr("en", "collection_err_no_cs2").Contains("non-CS2") &&
              Languages.Tr("en", "del2").Contains("cost bandwidth"),
            "english: audit corrections for dialogs, hints, tooltips and buttons");
        Check(Enumerable.Range('А', 'я' - 'А' + 1).All(code => !Languages.Tr("en", "help_guide_text").Contains((char)code)) &&
              !Languages.Tr("en", "queue_empty").Contains("fun in here"),
            "english: guides have no Cyrillic and queue empty text is idiomatic");
        Check(Languages.Tr("en", "group_delete_text").Contains("will simply become a memory") &&
              Languages.Tr("en", "group_log_maps_saved") == "Map groups for {name}: {groups}" &&
              Languages.Tr("en", "web_help_text").Contains("https://.../3070290043.zip") &&
              Languages.Tr("en", "id_dl_queued").Contains("added to Downloads"),
            "english: minor grammar and URL example corrections applied");
        foreach (string key in new[]
                 {
                     "note_map_read_error_prefix", "note_map_folder_unavailable", "note_workshop_no_data",
                     "cloud_err_private_link", "yandex_link_not_public_detail", "no_preview", "authors_on",
                     "unsafe_path", "a11y_map_list", "err_web_no_link", "err_steam_no_map_files",
                     "err_map_files_missing_after_install", "log_temp_archive_delete_failed",
                 })
        {
            Check(Languages.Tr(key == "no_preview" ? "ru" : "en", key) != key &&
                  Languages.Tr("en", key).Length > 0 && Languages.Tr("ru", key).Length > 0,
                "english: previously hardcoded message localized in both languages - " + key);
        }
        Check(Languages.Tr("en", "note_workshop_no_data", ("code", 42)).Contains("42") &&
              Languages.Tr("ru", "log_temp_archive_delete_failed", ("pid", "123")).Contains("123"),
            "english: localized diagnostics keep their placeholders");

        // Авторы и соавторы: только официальный блок Created by, создатель из Steam API - главный автор.
        const string creatorsHtml =
            "<html><body><div class=\"rightDetailsBlock\"><div class=\"creatorsBlock\">" +
            "<div data-panel=\"{&quot;flow-children&quot;:&quot;column&quot;}\" class=\"friendBlock persona online\" data-miniprofile=\"116002616\">" +
            "<a class=\"friendBlockLinkOverlay\" href=\"https://steamcommunity.com/id/cold98\"></a>" +
            "<div class=\"friendBlockContent\"> Microrost<br> <span class=\"friendSmallText\"> Online </span> </div></div>" +
            "<div data-panel=\"{&quot;flow-children&quot;:&quot;column&quot;}\" class=\"friendBlock persona offline\" data-miniprofile=\"1664903469\">" +
            "<a class=\"friendBlockLinkOverlay\" href=\"https://steamcommunity.com/profiles/76561199625169197\"></a>" +
            "<div class=\"friendBlockContent\"> VISral<br> <span class=\"friendSmallText\"> Offline </span> </div></div>" +
            "</div><div class=\"commentthread\"><div class=\"friendBlock\" data-miniprofile=\"828742660\"><div class=\"friendBlockContent\"> Commenter<br></div></div></div></div></body></html>";
        var creators = SteamAPI.ParsePeopleHtml(creatorsHtml);
        Check(creators.Count == 2 && creators[0].Name == "Microrost" && creators[0].SteamId == "76561198076268344" &&
              creators[1].Name == "VISral" && creators[1].SteamId == "76561199625169197",
            "authors: only creatorsBlock parsed, custom profile URL resolved through data-miniprofile");
        var assigned = SteamAPI.AssignAuthors(creators, "76561199625169197");
        Check(assigned.Author == "VISral" && assigned.Coauthors.SequenceEqual(new[] { "Microrost" }),
            "authors: Steam API creator is the author, the other creator is visible as coauthor");
        var assignedOther = SteamAPI.AssignAuthors(creators, "76561198076268344");
        Check(assignedOther.Author == "Microrost" && assignedOther.Coauthors.SequenceEqual(new[] { "VISral" }),
            "authors: author follows creator field, not page order");
        Check(PersonEntry.CurrentSchema >= 2 && new PersonEntry().Schema == 0,
            "authors: old cached entries without schema are outdated and refreshed");

        static bool ValidId(string? value)
        {
            var method = typeof(MainForm).GetMethod("IsValidWorkshopId", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            return method is not null && (bool)method.Invoke(null, new object?[] { value })!;
        }
        Check(ValidId("3073553926") && ValidId(" 3387284574 ") && !ValidId("") && !ValidId("abc") &&
              !ValidId("12345") && !ValidId("-3073553926") && !ValidId(new string('9', 21)),
            "download by ID: only numeric Workshop IDs of reasonable length are accepted");
        var parseWorkshop = typeof(MainForm).GetMethod("TryParseWorkshopInput", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(parseWorkshop is not null, "download by ID: link/ID parser available");
        if (parseWorkshop is not null)
        {
            (bool Ok, string Id) Parse(string? input)
            {
                object?[] parseArgs = { input, null };
                bool ok = (bool)parseWorkshop.Invoke(null, parseArgs)!;
                return (ok, ok ? (string)parseArgs[1]! : "");
            }
            Check(Parse("3387284574") == (true, "3387284574") &&
                  Parse("https://steamcommunity.com/sharedfiles/filedetails/?id=3387284574") == (true, "3387284574") &&
                  Parse("https://steamcommunity.com/workshop/filedetails/?id=3073553926&searchtext=x") == (true, "3073553926") &&
                  Parse("steamcommunity.com/sharedfiles/filedetails/?id=3387284574") == (true, "3387284574") &&
                  Parse("  \"https://steamcommunity.com/sharedfiles/filedetails/?id=3387284574\" ") == (true, "3387284574") &&
                  Parse("steam://url/CommunityFilePage/3387284574") == (true, "3387284574"),
                "download by ID: numeric ID and Steam Workshop link forms resolve to the same ID");
            Check(!Parse("https://example.com/sharedfiles/filedetails/?id=3387284574").Ok &&
                  !Parse("https://steamcommunity.com/sharedfiles/filedetails/?id=abc").Ok &&
                  !Parse("not a link or id").Ok && !Parse("").Ok,
                "download by ID: foreign links and garbage are rejected");
        }
        Check(Languages.Tr("ru", "id_dl_prompt").Split('\n').Length == 2 &&
              Languages.Tr("ru", "id_dl_prompt").Split('\n')[1].StartsWith("SteamCMD скачает её в папку 730:", StringComparison.Ordinal) &&
              Languages.Tr("en", "id_dl_prompt").Split('\n').Length == 2 &&
              Languages.Tr("en", "id_dl_prompt").Split('\n')[1].StartsWith("SteamCMD will download", StringComparison.Ordinal) &&
              Languages.Tr("ru", "id_dl_prompt").Contains("ID карты или ссылку") &&
              Languages.Tr("ru", "dl_choose_steam_update") == "SteamCMD" && Languages.Tr("en", "dl_choose_steam_update") == "SteamCMD" &&
              !Languages.Tr("ru", "dl_choose_update_hint").Contains("Steam (") &&
              Languages.Tr("en", "dl_choose_update_hint").Contains("SteamCMD is recommended"),
            "download dialogs: ID or link prompt on two lines, update window says SteamCMD only");

        // Точечные требования к credits.md и отсутствие журнала изменений в readme.
        string creditsHome = Path.Combine(root, "fresh-docs-v117");
        var freshPaths = RuntimePaths.Discover(creditsHome);
        Storage.SyncDocuments(freshPaths);
        string credits = File.ReadAllText(Path.Combine(creditsHome, "credits.md"), Encoding.UTF8)
            .Replace("\r\n", "\n").Replace('\r', '\n');
        Check(credits.Contains("## Автор\n") && !credits.Contains("## Авторы") && !credits.Contains("идея, требования, проверка") &&
              credits.Contains("Иконка `icon.png`, `icon.ico`"), "credits: author line kept, icon moved to author");
        Check(!credits.Contains("## Картинки и иконка") && !credits.Contains("## Языки интерфейса") &&
              !credits.Contains("## Что не входит в поставку") && !credits.Contains("flags.dat.gz") &&
              !credits.Contains("ZWJ") && !credits.Contains("цветные слои") &&
              !credits.Contains("ValveResourceFormat - библиотека"),
            "credits: requested sections and duplicated descriptions removed");
        Check(credits.Contains("Исходники: https://github.com/ValveResourceFormat/ValveResourceFormat, сайт: https://s2v.app.") &&
              credits.Contains("The MIT License (MIT)") && credits.Contains("DO WHAT THE FUCK YOU WANT TO PUBLIC LICENSE") &&
              credits.Contains("## Emoji.Wpf и цветные эмодзи") && credits.Contains("Segoe UI Emoji, Segoe UI и Consolas"),
            "credits: clean links, MIT and WTFPL texts, system fonts in Emoji section preserved");
        char[] forbiddenPunctuation = { '\u2010', '\u2011', '\u2012', '\u2013', '\u2014', '\u2015', '\u2212', '\u2018', '\u2019', '\u201A', '\u201B', '\u201C', '\u201D', '\u201E', '\u201F', '\u00AB', '\u00BB' };
        Check(!credits.Any(ch => forbiddenPunctuation.Contains(ch)), "credits: only straight quotes and ordinary hyphens");
        string newReadme = File.ReadAllText(Path.Combine(creditsHome, "readme.md"), Encoding.UTF8);
        var readmeHeadings = newReadme.Split('\n').Where(line => line.StartsWith("## ", StringComparison.Ordinal))
            .Select(line => line.Trim()).ToArray();
        Check(readmeHeadings.SequenceEqual(new[] { "## Руководство", "## Где хранятся данные?", "## Ограничения", "## Сборка" }) &&
              !newReadme.Contains("Что нового") && !newReadme.Contains("## Возможности") &&
              !newReadme.Contains("Честная работа") && !newReadme.Contains("VAC"),
            "readme v1.1.10: only guide, data location, limitations and build sections remain");
        Check(newReadme.Contains("Текущая версия: **v1.1.10**") && newReadme.Contains("excluded_search_paths") &&
              newReadme.Contains("Скачать по ID") && newReadme.Contains("Steam (SteamCMD), Яндекс.Диск, веб-каталог") &&
              newReadme.Contains("2D-схема") && newReadme.Contains("иконк") &&
              credits.StartsWith("# NiceSlop: map manager v1.1.10", StringComparison.Ordinal),
            "readme/credits v1.1.10: version header, map manager guide and credits kept");
        Check(generatedHashes.Contains("878E9FC1E51D2B8337E505AEDB924043982E34040A793DF26C04A47FE8E4AE48") &&
              generatedHashes.Contains("FF5BEA0DE2BC82C416D4BF144EB36EE7D0CB1FDD4EAE04AA8D3B9B65E8DB15D9") &&
              generatedHashes.Contains("0E82F347156B539EE0875D195021E85453D8A2C25F432F1A2F71D6C1BC8E9828"),
            "docs: hashes of generated v1.1.4 and v1.1.8 readme/credits are known so old profile copies are updated");
    }

    private static void MakeTestBsp(string path, int version)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = new List<byte>(Encoding.ASCII.GetBytes("VBSP"));
        bytes.AddRange(BitConverter.GetBytes(version));
        bytes.AddRange(new byte[64]);
        File.WriteAllBytes(path, bytes.ToArray());
    }

    /// <summary>
    /// Регрессии v1.1.9: добавленный вручную корень SteamLibrary/Steam должен находить
    /// установленные игры внутри своего steamapps; удаление ручного родителя не должно
    /// скрывать отдельно автонайденный дочерний steamapps.
    /// </summary>
    private static void TestManualSteamLibrarySearch(string tempRoot)
    {
        string root = Path.Combine(tempRoot, "manual-steam-library");
        string library = Path.Combine(root, "SteamLibrary");
        string steamapps = Path.Combine(library, "steamapps");
        string common = Path.Combine(steamapps, "common");
        string cs2Dir = Path.Combine(common, "Counter-Strike Global Offensive");
        string cs2Maps = Path.Combine(cs2Dir, "game", "csgo", "maps");
        string addonMaps = Path.Combine(cs2Dir, "game", "csgo_addons", "ze_manual", "maps");
        string cssDir = Path.Combine(common, "Counter-Strike Source");
        string cssMaps = Path.Combine(cssDir, "cstrike", "maps");
        string workshop730 = Path.Combine(steamapps, "workshop", "content", "730");
        Directory.CreateDirectory(cs2Maps);
        Directory.CreateDirectory(addonMaps);
        Directory.CreateDirectory(cssMaps);
        Directory.CreateDirectory(workshop730);
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_730.acf"),
            "\"AppState\" { \"appid\" \"730\" \"installdir\" \"Counter-Strike Global Offensive\" }");
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_240.acf"),
            "\"AppState\" { \"appid\" \"240\" \"installdir\" \"Counter-Strike Source\" }");
        File.WriteAllBytes(Path.Combine(cs2Maps, "de_manual_lib.vpk"),
            BuildVpk(("maps", "de_manual_lib", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        File.WriteAllBytes(Path.Combine(addonMaps, "ze_manual_addon.vpk"),
            BuildVpk(("maps", "ze_manual_addon", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        MakeTestBsp(Path.Combine(cssMaps, "cs_manual_lib.bsp"), 20);

        var steamappsRoots = CoreLib.FindSteamAppsRoots(new[] { library });
        Check(steamappsRoots.Count == 1 &&
              PathStandard.Key(steamappsRoots[0]) == PathStandard.Key(steamapps),
            "manual steam: SteamLibrary root resolves to its steamapps");
        var nestedRoots = CoreLib.FindSteamAppsRoots(new[] { cs2Dir });
        Check(nestedRoots.Count == 1 && PathStandard.Key(nestedRoots[0]) == PathStandard.Key(steamapps),
            "manual steam: game folder inside steamapps resolves to steamapps");
        Check(PathStandard.Key(CoreLib.FindWorkshop730(new[] { library })) == PathStandard.Key(workshop730),
            "manual steam: workshop 730 folder found under SteamLibrary root");

        // Так же Workspace собирает автонайденные и ручные steamapps перед DiscoverInstalls.
        var allRoots = CoreLib.DedupePaths(CoreLib.DetectDirs().Concat(steamappsRoots));
        var installs = GameMapLibrary.DiscoverInstalls(allRoots)
            .Where(folder => CoreLib.IsPathExcluded(folder.GameDir, new[] { library }))
            .ToList();
        var cs2Install = installs.FirstOrDefault(folder => folder.Game == MapGames.Cs2 &&
            PathStandard.Key(folder.GameDir) == PathStandard.Key(cs2Dir));
        var cssInstall = installs.FirstOrDefault(folder => folder.Game == MapGames.Css &&
            PathStandard.Key(folder.GameDir) == PathStandard.Key(cssDir));
        Check(cs2Install is not null && cssInstall is not null,
            "manual steam: installed games inside added SteamLibrary are discovered");
        var scan = GameMapLibrary.ScanDetailed(new GameScanOptions
        {
            KnownInstalls = installs,
            ExtraRoots = new[] { library },
            MetaBase = Path.Combine(root, "meta"),
        });
        Check(scan.Maps.Any(map => map.Id == "cs2:de_manual_lib" && map.Builtin),
            "manual steam: CS2 core VPK inside added SteamLibrary is found");
        Check(scan.Maps.Any(map => map.Id == "cs2:ze_manual_addon" && !map.Builtin),
            "manual steam: CS2 addon VPK inside added SteamLibrary is found");
        Check(scan.Maps.Any(map => map.Id == "css:cs_manual_lib" && map.Builtin),
            "manual steam: CSS core BSP inside added SteamLibrary is found");

        // Удаление ручного родителя не добавляет его в исключения и не скрывает дочерний steamapps.
        var afterManualParentRemoved = CoreLib.ActiveSearchPaths(
            Array.Empty<string>(), new[] { steamapps }, Array.Empty<string>());
        Check(afterManualParentRemoved.Count == 1 &&
              PathStandard.Key(afterManualParentRemoved[0]) == PathStandard.Key(steamapps),
            "manual steam: removing SteamLibrary parent keeps auto steamapps active");
        Check(CoreLib.PruneShadowingExclusions(new[] { steamapps }, new[] { library }).Count == 0,
            "manual steam: legacy parent exclusion no longer hides detected steamapps");
        var legacyParentExcluded = CoreLib.ActiveSearchPaths(
            Array.Empty<string>(), new[] { steamapps }, new[] { library });
        Check(legacyParentExcluded.Count == 1 &&
              PathStandard.Key(legacyParentExcluded[0]) == PathStandard.Key(steamapps),
            "manual steam: child detected root is listed even with legacy parent exclusion");
        Check(CoreLib.PruneShadowingExclusions(new[] { steamapps }, new[] { steamapps }).Count == 1,
            "manual steam: exact auto steamapps exclusion is kept");
        Check(CoreLib.ActiveSearchPaths(Array.Empty<string>(), new[] { steamapps }, new[] { steamapps }).Count == 0,
            "manual steam: removed auto steamapps stays hidden");
        var parentWithChildExcluded = CoreLib.ActiveSearchPaths(new[] { library }, new[] { steamapps }, new[] { steamapps });
        Check(parentWithChildExcluded.Count == 1 &&
              PathStandard.Key(parentWithChildExcluded[0]) == PathStandard.Key(library),
            "manual steam: active manual parent survives exclusion of child steamapps");
    }

    /// <summary>
    /// Проверяет, что тестовые сайты TXT/HTML/JSON читаются штатным парсером веб-каталога
    /// и содержат пять реальных карт из локальной папки 730.
    /// </summary>
    private static void TestWebTestSites()
    {
        string root = Path.Combine(FindWorkspaceRoot(), "test_sites");
        string[] expectedIds = { "3073553926", "3073875025", "3101494948", "3622454435", "3824131816" };
        var cases = new[]
        {
            (Path: Path.Combine(root, "site_txt", "maps.txt"), Base: "http://127.0.0.1:8781/maps.txt", Name: "txt"),
            (Path: Path.Combine(root, "site_html", "maps.html"), Base: "http://127.0.0.1:8782/maps.html", Name: "html"),
            (Path: Path.Combine(root, "site_json", "maps.json"), Base: "http://127.0.0.1:8783/maps.json", Name: "json"),
        };
        foreach (var item in cases)
        {
            Check(File.Exists(item.Path), "test site exists: " + item.Name);
            if (!File.Exists(item.Path))
            {
                continue;
            }
            var entries = Catalog.ParseWebCatalog(File.ReadAllText(item.Path, Encoding.UTF8), item.Base);
            Check(entries.Count == 5 && expectedIds.All(entries.ContainsKey),
                "test site parsed: " + item.Name + " contains five expected map IDs");
            Check(expectedIds.All(id => entries.TryGetValue(id, out var entry) &&
                                        entry.Source == "web" &&
                                        entry.Url.StartsWith("http://127.0.0.1:", StringComparison.Ordinal) &&
                                        entry.Url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
                "test site parsed: " + item.Name + " has absolute zip URLs");
        }
        string jsonPath = Path.Combine(root, "site_json", "maps.json");
        if (File.Exists(jsonPath))
        {
            var entries = Catalog.ParseWebCatalog(File.ReadAllText(jsonPath, Encoding.UTF8),
                "http://127.0.0.1:8783/maps.json");
            Check(entries.TryGetValue("3073553926", out var jsonEntry) &&
                  jsonEntry.Title == "ze_defense3002_p" &&
                  jsonEntry.MapName == "ze_defense3002_p" &&
                  jsonEntry.Mode == "ZE" &&
                  jsonEntry.Size == 169553563 &&
                  jsonEntry.Modified == 1751890419 &&
                  !string.IsNullOrWhiteSpace(jsonEntry.PreviewUrl) &&
                  jsonEntry.Tags == "test, ze",
                "test site JSON: metadata, size, date, preview and mode parsed");
            Check(entries.Values.Select(entry => entry.Mode).OrderBy(mode => mode).SequenceEqual(
                    new[] { "KZ_BHOP", "MG_COOP", "SURF", "ZE", "ZM" }),
                "test site JSON: covers all five modes");
        }
    }

    /// <summary>
    /// Проверяет три 2D-проекции геометрии, overview и разметку точек на холсте.
    /// </summary>
    private static void TestMapPlan(string tempRoot)
    {
        var overview = MapOverview.Parse("\"de_mirage\" { \"material\" \"overviews/de_mirage\" \"pos_x\" \"-3230\" \"pos_y\" \"1713\" \"scale\" \"5.00\" \"rotate\" \"0\" }");
        Check(overview is not null && overview.Scale == 5 && overview.PosX == -3230 && overview.PosY == 1713,
            "overview: pos_x, pos_y and scale parsed");
        var point = overview?.WorldToImage(new System.Numerics.Vector3(0, 0, 0), 1024, 1024);
        Check(point is not null && Math.Abs(point.Value.X - 646f) < 1f && Math.Abs(point.Value.Y - 342.6f) < 1f,
            "overview: world coordinates convert to radar pixels");
        var planView = new MapPlanView { Size = new Size(640, 480) };
        planView.SetData(new[]
        {
            new MapPlanPoint { Key = "a", ClassName = "logic_relay", TargetName = "relay", X = 0, Y = 0 },
            new MapPlanPoint { Key = "b", ClassName = "trigger_multiple", TargetName = "trig", X = 100, Y = 100 },
        }, null, null);
        Check(planView.PointCount == 2 && planView.TryGetScreenPoint("a", out var screenA) &&
              screenA.X >= 0 && screenA.X <= planView.Width && screenA.Y >= 0 && screenA.Y <= planView.Height,
            "map plan: points are placed on the 2D canvas");
        var topAxes = MapSchemeProjectionInfo.Get(MapSchemeProjection.Top);
        var frontAxes = MapSchemeProjectionInfo.Get(MapSchemeProjection.Front);
        var sideAxes = MapSchemeProjectionInfo.Get(MapSchemeProjection.Side);
        Check(topAxes.Horizontal == 0 && topAxes.Vertical == 1 && topAxes.Depth == 2 &&
              topAxes.Title == "Top (X/Y)" && topAxes.DepthAxisName == "Z",
            "map scheme: Top uses X/Y and colors by Z");
        Check(frontAxes.Horizontal == 1 && frontAxes.Vertical == 2 && frontAxes.Depth == 0 &&
              frontAxes.Title == "Front (Y/Z)" && frontAxes.DepthAxisName == "X",
            "map scheme: Front uses Y/Z and colors by X");
        Check(sideAxes.Horizontal == 0 && sideAxes.Vertical == 2 && sideAxes.Depth == 1 &&
              sideAxes.Title == "Side (X/Z)" && sideAxes.DepthAxisName == "Y",
            "map scheme: Side uses X/Z and colors by Y");
        Check(Languages.Tr("ru", "media_plan_loading").Contains("Строю") &&
              !Languages.Tr("ru", "media_plan_loading").Contains("не найдена") &&
              Languages.Tr("en", "media_plan_loading").Contains("Building") &&
              !Languages.Tr("en", "media_plan_loading").Contains("No geometry"),
            "map scheme: loading message is distinct from the empty state");
        Check(Languages.Tr("ru", "media_plan_caption").Contains("{projection}") &&
              Languages.Tr("ru", "media_plan_caption").Contains("{axis}") &&
              Languages.Tr("en", "media_plan_caption").Contains("{projection}") &&
              Languages.Tr("en", "media_plan_caption").Contains("{axis}"),
            "map scheme: caption includes projection and color axis");

        var cs2 = GameMapLibrary.DiscoverInstalls().FirstOrDefault(folder => folder.Game == MapGames.Cs2);
        if (cs2 is not null)
        {
            string mapVpk = Path.Combine(cs2.MapsDir, "de_mirage.vpk");
            string basePak = Path.Combine(cs2.GameDir, "game", "csgo", "pak01_dir.vpk");
            if (File.Exists(mapVpk) && File.Exists(basePak))
            {
                var scheme = MapSchemeBuilder.Build(mapVpk, "de_mirage", null, default, 512);
                Check(scheme.HasGeometry && scheme.TriangleCount > 100000 &&
                      scheme.Projections.Count == MapSchemeProjectionInfo.All.Count &&
                      MapSchemeProjectionInfo.All.All(projection =>
                          scheme.GetProjection(projection) is { HasGeometry: true, DrawnTriangleCount: > 5000 }),
                    "map scheme: geometry triangles rendered for Top, Front and Side");
                Check(scheme.Min.Z < scheme.Max.Z,
                    "map scheme: world height range is present");
                foreach (var projection in MapSchemeProjectionInfo.All)
                {
                    var projectionData = scheme.GetProjection(projection);
                    Check(projectionData is { Png.Length: > 8 } &&
                          projectionData.Png[0] == 0x89 && projectionData.Png[1] == 0x50,
                        "map scheme: PNG signature present for " + projection);
                    try
                    {
                        using var pngStream = new MemoryStream(projectionData!.Png, writable: false);
                        using var pngImage = Image.FromStream(pngStream, false, true);
                        Check(pngImage.Width >= 64 && pngImage.Height >= 64 &&
                              pngImage.Width <= 512 && pngImage.Height <= 512,
                            "map scheme: rendered image follows projection bounds for " + projection);
                    }
                    catch (Exception error)
                    {
                        Console.WriteLine("  scheme image error: " + error.Message);
                        Check(false, "map scheme: rendered image has requested size for " + projection);
                    }
                }
                var cached = MapSchemeBuilder.Build(mapVpk, "de_mirage", "test-scheme-cache", default, 512);
                var cachedAgain = MapSchemeBuilder.Build(mapVpk, "de_mirage", "test-scheme-cache", default, 512);
                Check(ReferenceEquals(cached, cachedAgain) && cached.HasGeometry,
                    "map scheme: cache returns the same rendered scheme");
                var media = LocalMapMedia.LoadForMapSource(mapVpk, "de_mirage", basePak);
                Check(media.Icons.Count > 0 && media.Icons[0].ContentType == "image/svg+xml",
                    "local media: official map icon read as SVG from base pak");
                Check(media.Radars.Count > 0, "local media: official radar read from base pak");
                if (media.Icons.Count > 0)
                {
                    var raster = NiceSlop.EmojiRender.SvgRenderer.Render(media.Icons[0].Data, 64, 64);
                    Check(raster is not null && raster.Pixels.Length == 64 * 64 * 4,
                        "map icon: official SVG icon rendered to raster");
                }
                var again = LocalMapMedia.LoadForMapSource(mapVpk, "de_mirage", basePak);
                Check(again.Radars.Count == media.Radars.Count && again.Icons.Count == 1,
                    "local media: base pak icon and radar are not duplicated");
            }
            else
            {
                Console.WriteLine("SKIP map plan real: de_mirage.vpk or pak01_dir.vpk is absent");
            }
        }
        else
        {
            Console.WriteLine("SKIP map plan real: CS2 install is absent");
        }
    }

    /// <summary>
    /// Проверяет связанные файлы личной карты для точечного удаления: BSP и sidecar-файлы.
    /// </summary>
    private static void TestMapFileHelpers()
    {
        string folder = Path.Combine(_scratch, "related-files");
        Directory.CreateDirectory(folder);
        string bsp = Path.Combine(folder, "ze_personal.bsp");
        MakeTestBsp(bsp, 20);
        foreach (var sidecar in new[] { ".nav", ".txt", ".jpg", ".png", ".kv", ".cache" })
        {
            File.WriteAllText(Path.Combine(folder, "ze_personal" + sidecar), "sidecar");
        }
        Check(GameMapLibrary.RelatedFiles(bsp).Count == 7,
            "delete helpers: BSP and six same-name sidecars");
    }

    /// <summary>
    /// Строгий фильтр трёх игр: синтетические установки с манифестами Steam и реальные
    /// установленные CSS (240), CS:GO (4465480) и CS2 (730) на этой машине.
    /// </summary>
    private static void TestStrictGameDetection(string tempRoot)
    {
        string root = Path.Combine(_scratch, "strict-games");
        string steamapps = Path.Combine(root, "fakesteam", "steamapps");
        string common = Path.Combine(steamapps, "common");
        string cssDir = Path.Combine(common, "CSS Custom Dir");
        string csgoDir = Path.Combine(common, "GO Legacy Custom");
        string cs2Dir = Path.Combine(common, "CS2 Custom");
        string cssMaps = Path.Combine(cssDir, "cstrike", "maps");
        string cssDownload = Path.Combine(cssDir, "cstrike", "download", "maps");
        string csgoMaps = Path.Combine(csgoDir, "csgo", "maps");
        string cs2Maps = Path.Combine(cs2Dir, "game", "csgo", "maps");
        string addonMaps = Path.Combine(cs2Dir, "game", "csgo_addons", "myaddon", "maps");
        Directory.CreateDirectory(steamapps);
        Directory.CreateDirectory(cssMaps);
        Directory.CreateDirectory(cssDownload);
        Directory.CreateDirectory(csgoMaps);
        Directory.CreateDirectory(cs2Maps);
        Directory.CreateDirectory(addonMaps);
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_240.acf"), "\"AppState\" { \"appid\" \"240\" \"installdir\" \"CSS Custom Dir\" }");
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_4465480.acf"), "\"AppState\" { \"appid\" \"4465480\" \"installdir\" \"GO Legacy Custom\" }");
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_730.acf"), "\"AppState\" { \"appid\" \"730\" \"installdir\" \"CS2 Custom\" }");
        MakeTestBsp(Path.Combine(cssMaps, "cs_assault.bsp"), 20);
        MakeTestBsp(Path.Combine(cssDownload, "ze_silent_hill_v3_0.bsp"), 20);
        MakeTestBsp(Path.Combine(cssDownload, "ze_silent_hill_v3_0.nav"), 0); // не BSP: должен остаться sidecar и не попасть в список
        MakeTestBsp(Path.Combine(csgoMaps, "de_dust2.bsp"), 21);
        MakeTestBsp(Path.Combine(csgoMaps, "hl2_wrong.bsp"), 20);
        File.WriteAllBytes(Path.Combine(cs2Maps, "de_mirage.vpk"),
            BuildVpk(("maps", "de_mirage", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        File.WriteAllBytes(Path.Combine(cs2Maps, "de_mirage_vanity.vpk"),
            BuildVpk(("maps", "de_mirage_vanity", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        File.WriteAllBytes(Path.Combine(cs2Maps, "error.vpk"), BuildVpk(("maps", "error", "vmap_c", Encoding.UTF8.GetBytes("x"))));
        File.WriteAllBytes(Path.Combine(addonMaps, "ze_addon.vpk"),
            BuildVpk(("maps", "ze_addon", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        File.WriteAllBytes(Path.Combine(addonMaps, "ze_addon_skybox.vpk"),
            BuildVpk(("maps", "ze_addon_skybox", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        // Чужая игра без манифеста не становится установкой NiceSlop.
        MakeTestBsp(Path.Combine(common, "Team Fortress 2", "tf", "maps", "bad_bsp.bsp"), 20);

        var folders = GameMapLibrary.DiscoverInstalls(new[] { steamapps });
        Equal(folders.Count, 3, "strict: exactly three games discovered by App ID manifests");
        var cssFolder = folders.FirstOrDefault(folder => folder.Game == MapGames.Css);
        var csgoFolder = folders.FirstOrDefault(folder => folder.Game == MapGames.Csgo);
        var cs2Folder = folders.FirstOrDefault(folder => folder.Game == MapGames.Cs2);
        Check(cssFolder is not null && cssFolder.AppId == "240" && PathStandard.Key(cssFolder.GameDir) == PathStandard.Key(cssDir) &&
              PathStandard.Key(cssFolder.MapsDir) == PathStandard.Key(cssMaps) &&
              PathStandard.Key(cssFolder.DownloadMapsDir) == PathStandard.Key(cssDownload),
            "strict: CSS app 240 uses cstrike\\maps and cstrike\\download\\maps");
        Check(csgoFolder is not null && csgoFolder.AppId == "4465480" && PathStandard.Key(csgoFolder.GameDir) == PathStandard.Key(csgoDir) &&
              PathStandard.Key(csgoFolder.MapsDir) == PathStandard.Key(csgoMaps),
            "strict: separate CS:GO app 4465480 found by manifest installdir");
        Check(cs2Folder is not null && cs2Folder.AppId == "730" && PathStandard.Key(cs2Folder.MapsDir) == PathStandard.Key(cs2Maps),
            "strict: CS2 app 730 found by manifest installdir");

        string meta = Path.Combine(root, "meta");
        var installsScan = GameMapLibrary.ScanDetailed(new GameScanOptions { KnownInstalls = folders, MetaBase = meta });
        var maps = installsScan.Maps;
        var cssCore = maps.FirstOrDefault(map => map.Id == "css:cs_assault");
        var cssDownloaded = maps.FirstOrDefault(map => map.Id == "css:ze_silent_hill_v3_0");
        Check(cssCore is not null && cssCore.Builtin && cssCore.Game == "css" && cssCore.LocalKind == "core-bsp" &&
              PathStandard.Key(cssCore.LocalPath) == PathStandard.Key(Path.Combine(cssMaps, "cs_assault.bsp")) && cssCore.DownloadSource == "game",
            "strict: CSS built-in BSP from cstrike\\maps is builtin core-bsp");
        Check(cssDownloaded is not null && !cssDownloaded.Builtin && cssDownloaded.Mode == "ZE" && cssDownloaded.Game == "css" &&
              cssDownloaded.LocalKind == "bsp-file" && cssDownloaded.DownloadSource == "local" &&
              PathStandard.Key(cssDownloaded.LocalPath) == PathStandard.Key(Path.Combine(cssDownload, "ze_silent_hill_v3_0.bsp")),
            "strict: CSS downloaded server map is personal, not builtin, mode ZE");
        Check(!maps.Any(map => map.RawId == "ze_silent_hill_v3_0.nav"), "strict: BSP sidecar .nav is not a map");
        Check(maps.Any(map => map.Id == "csgo:de_dust2" && map.Game == "csgo" && map.Builtin && map.LocalKind == "core-bsp"),
            "strict: CS:GO built-in v21 BSP from csgo legacy\\csgo\\maps");
        Check(!maps.Any(map => map.Id == "csgo:hl2_wrong"), "strict: wrong BSP version in CS:GO folder not listed");
        Check(installsScan.Issues.Any(issue => issue.Path.EndsWith("hl2_wrong.bsp", StringComparison.OrdinalIgnoreCase) &&
              issue.Reason.Contains("версии 20")), "strict: wrong BSP version reported as scan issue");
        Check(maps.Any(map => map.Id == "cs2:de_mirage" && map.Builtin && map.Game == "cs2" && map.LocalKind == "core-vpk"),
            "strict: CS2 core VPK listed as builtin");
        Check(!maps.Any(map => map.Id.Contains("vanity", StringComparison.OrdinalIgnoreCase)) && !maps.Any(map => map.RawId == "error"),
            "strict: CS2 vanity and error packages excluded");
        var addon = maps.FirstOrDefault(map => map.Id == "cs2:ze_addon");
        Check(addon is not null && !addon.Builtin && addon.Game == "cs2" && addon.LocalKind == "vpk-file" &&
              PathStandard.Key(addon.LocalPath) == PathStandard.Key(Path.Combine(addonMaps, "ze_addon.vpk")),
            "strict: personal CS2 addon VPK from game\\csgo_addons listed and not builtin");
        Check(!maps.Any(map => map.Id == "cs2:ze_addon_skybox"), "strict: addon skybox VPK is not a separate map");
        Check(!maps.Any(map => map.Id.Contains("bad_bsp")), "strict: other game folder is not an install");
        Check(maps.All(map => map.Game is MapGames.Css or MapGames.Csgo or MapGames.Cs2), "strict: only CSS, CS:GO and CS2 maps in list");

        string personal = Path.Combine(root, "personal");
        MakeTestBsp(Path.Combine(personal, "ze_css_personal.bsp"), 20);
        MakeTestBsp(Path.Combine(personal, "bhop_rules.bsp"), 21);
        MakeTestBsp(Path.Combine(personal, "random_neutral.bsp"), 21);
        MakeTestBsp(Path.Combine(personal, "de_neutral.bsp"), 20);
        MakeTestBsp(Path.Combine(personal, "coop_surprise.bsp"), 99);
        MakeTestBsp(Path.Combine(personal, "Team Fortress 2", "tf", "maps", "surf_tf.bsp"), 21);
        MakeTestBsp(Path.Combine(personal, "Half-Life 2", "hl2", "maps", "ze_hl2.bsp"), 20);
        MakeTestBsp(Path.Combine(personal, "Portal", "portal", "maps", "ze_portal.bsp"), 20);
        Directory.CreateDirectory(Path.Combine(personal, "Dota 2 Beta", "game", "dota"));
        File.WriteAllBytes(Path.Combine(personal, "Dota 2 Beta", "game", "dota", "ze_dota.vpk"),
            BuildVpk(("maps", "ze_dota", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        string dotaWorkshop = Path.Combine(personal, "steamapps", "workshop", "content", "570", "12345", "maps");
        Directory.CreateDirectory(dotaWorkshop);
        File.WriteAllBytes(Path.Combine(dotaWorkshop, "ze_dota_workshop.vpk"),
            BuildVpk(("maps", "ze_dota_workshop", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        File.WriteAllBytes(Path.Combine(personal, "kz_my_map.vpk"),
            BuildVpk(("maps", "kz_my_map", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        File.WriteAllBytes(Path.Combine(personal, "broken.bsp"), Encoding.ASCII.GetBytes("not a vbsp file"));
        File.WriteAllBytes(Path.Combine(personal, "junk.vpk"), new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

        var personalScan = GameMapLibrary.ScanDetailed(new GameScanOptions
        {
            KnownInstalls = folders, MetaBase = meta, ExtraRoots = new[] { personal },
        });
        var personalMaps = personalScan.Maps.Where(map => map.LocalPath.Contains("personal", StringComparison.OrdinalIgnoreCase)).ToList();
        Check(personalMaps.Any(map => map.Id == "css:ze_css_personal" && map.Mode == "ZE" && map.Game == "css"),
            "strict: neutral personal folder v20 community map recognized as CSS");
        Check(personalMaps.Any(map => map.Id == "csgo:bhop_rules" && map.Mode == "KZ_BHOP" && map.Game == "csgo"),
            "strict: v21 community map recognized as CS:GO and KZ_BHOP");
        Check(personalMaps.Any(map => map.Id == "cs2:kz_my_map" && map.Mode == "KZ_BHOP" && map.Game == "cs2"),
            "strict: personal VPK map recognized as CS2 and KZ_BHOP");
        Check(!personalMaps.Any(map => map.RawId is "random_neutral" or "de_neutral" or "coop_surprise" or "surf_tf" or "ze_hl2" or "ze_portal" or "ze_dota" or "ze_dota_workshop" or "broken" or "junk"),
            "strict: uncertain, foreign, broken and non-map files are not added to the list");
        Check(personalScan.Issues.Any(issue => issue.Path.EndsWith("broken.bsp", StringComparison.OrdinalIgnoreCase) && issue.Kind == "corrupt"),
            "strict: corrupt BSP returns reason in scan issues");
        Check(personalScan.Issues.Any(issue => issue.Path.EndsWith("junk.vpk", StringComparison.OrdinalIgnoreCase) && issue.Kind == "read"),
            "strict: unreadable VPK returns reason in scan issues");
        Check(personalScan.Maps.All(map => map.Game is MapGames.Css or MapGames.Csgo or MapGames.Cs2),
            "strict: personal scan contains only three games");

        // ============ Реальные установки на машине пользователя ============
        var realInstalls = GameMapLibrary.DiscoverInstalls();
        var realCss = realInstalls.FirstOrDefault(folder => folder.Game == MapGames.Css);
        var realCsgo = realInstalls.FirstOrDefault(folder => folder.Game == MapGames.Csgo);
        var realCs2 = realInstalls.FirstOrDefault(folder => folder.Game == MapGames.Cs2);
        bool realPresent = realCss is not null && realCsgo is not null && realCs2 is not null &&
                           File.Exists(Path.Combine(realCss.DownloadMapsDir, "ze_silent_hill_v3_0.bsp")) &&
                           File.Exists(Path.Combine(realCsgo.MapsDir, "de_dust2.bsp"));
        if (!realPresent)
        {
            Console.WriteLine("SKIP real: installed CSS, CS:GO legacy and CS2 are absent on this machine");
        }
        else
        {
            Check(realCss!.AppId == "240" && realCsgo!.AppId == "4465480" && realCs2!.AppId == "730",
                "real: App IDs 240, 4465480, 730");
            Check(realCss.MapsDir.EndsWith(@"\common\Counter-Strike Source\cstrike\maps", StringComparison.OrdinalIgnoreCase) &&
                  realCss.DownloadMapsDir.EndsWith(@"\cstrike\download\maps", StringComparison.OrdinalIgnoreCase),
                "real: CSS standard and download map folders");
            Check(realCsgo!.GameDir.EndsWith(@"\common\csgo legacy", StringComparison.OrdinalIgnoreCase) &&
                  realCsgo.MapsDir.EndsWith(@"\csgo legacy\csgo\maps", StringComparison.OrdinalIgnoreCase),
                "real: CS:GO legacy separate folder csgo legacy\\csgo\\maps");
            Check(realCs2!.MapsDir.EndsWith(@"\Counter-Strike Global Offensive\game\csgo\maps", StringComparison.OrdinalIgnoreCase),
                "real: CS2 game\\csgo\\maps folder");
            string realMeta = Path.Combine(root, "real-meta");
            var realScan = GameMapLibrary.ScanDetailed(new GameScanOptions { KnownInstalls = realInstalls, MetaBase = realMeta });
            var realMaps = realScan.Maps;
            var realDownloaded = realMaps.FirstOrDefault(map => map.Id == "css:ze_silent_hill_v3_0");
            Check(realDownloaded is not null && realDownloaded.Game == "css" && realDownloaded.Mode == "ZE" &&
                  !realDownloaded.Builtin && realDownloaded.Installed && realDownloaded.MapName == "ze_silent_hill_v3_0" &&
                  PathStandard.Key(realDownloaded.LocalPath) == PathStandard.Key(Path.Combine(realCss.DownloadMapsDir, "ze_silent_hill_v3_0.bsp")),
                "real: ze_silent_hill_v3_0.bsp found as personal downloaded CSS map with mode ZE");
            var realCssCore = realMaps.FirstOrDefault(map => map.Id == "css:cs_assault");
            Check(realCssCore is not null && realCssCore.Builtin && realCssCore.Game == "css" &&
                  PathStandard.Key(realCssCore.LocalPath) == PathStandard.Key(Path.Combine(realCss.MapsDir, "cs_assault.bsp")),
                "real: CSS built-in cs_assault from cstrike\\maps distinguished from downloaded map");
            var realCsgoCore = realMaps.FirstOrDefault(map => map.Id == "csgo:de_dust2");
            Check(realCsgoCore is not null && realCsgoCore.Builtin && realCsgoCore.Game == "csgo" &&
                  PathStandard.Key(realCsgoCore.LocalPath) == PathStandard.Key(Path.Combine(realCsgo.MapsDir, "de_dust2.bsp")),
                "real: CS:GO built-in de_dust2 found in csgo legacy\\csgo\\maps");
            var realCsgoOffice = realMaps.FirstOrDefault(map => map.Id == "csgo:cs_office");
            Check(realCsgoOffice is not null && realCsgoOffice.Builtin && realCsgoOffice.Game == "csgo",
                "real: CS:GO built-in cs_office found");
            var realCs2Core = realMaps.FirstOrDefault(map => map.Id == "cs2:de_mirage");
            Check(realCs2Core is not null && realCs2Core.Builtin && realCs2Core.Game == "cs2" &&
                  PathStandard.Key(realCs2Core.LocalPath) == PathStandard.Key(Path.Combine(realCs2.MapsDir, "de_mirage.vpk")),
                "real: CS2 built-in de_mirage VPK found");
            var realAddon = realMaps.FirstOrDefault(map => map.Id == "cs2:cs_script_demo");
            Check(realAddon is not null && !realAddon.Builtin && realAddon.Game == "cs2" &&
                  PathStandard.Key(realAddon.LocalPath) == PathStandard.Key(Path.Combine(realCs2.GameDir, "game", "csgo_addons", "cs_script_demo", "maps", "cs_script_demo.vpk")),
                "real: CS2 personal addon cs_script_demo found in csgo_addons");
            // Состав личных addon-карт меняет сама CS2 (например, после запуска она может убрать
            // распакованный VPK). Проверяем только реально существующий сейчас файл, не требуя
            // от установленной игры наличия старой карты.
            string darkAddon = Path.Combine(realCs2.GameDir, "game", "csgo_addons", "s2fm_n4a_ds", "maps", "ze_dark_souls.vpk");
            if (File.Exists(darkAddon))
            {
                var darkMap = realMaps.FirstOrDefault(map => map.Id == "cs2:ze_dark_souls");
                Check(darkMap is not null && !darkMap.Builtin && darkMap.Game == "cs2" &&
                      PathStandard.Key(darkMap.LocalPath) == PathStandard.Key(darkAddon),
                    "real: CS2 personal addon ze_dark_souls found when its VPK is present");
            }
            else
            {
                Console.WriteLine("SKIP real: ze_dark_souls.vpk is currently absent from CS2 csgo_addons");
                Check(!realMaps.Any(map => map.Id == "cs2:ze_dark_souls"),
                    "real: absent CS2 addon VPK is not invented in scan result");
            }
            Check(realMaps.All(map => map.Game is MapGames.Css or MapGames.Csgo or MapGames.Cs2),
                "real: list contains only CSS, CS:GO and CS2 maps");
            // test_hardware и test_speakers - настоящие штатные карты из cstrike\maps, а не чужие игры.
            Check(realMaps.Any(map => map.Id == "css:test_hardware" && map.Builtin && map.LocalKind == "core-bsp") &&
                  !realMaps.Any(map => map.LocalPath.Contains("Team Fortress", StringComparison.OrdinalIgnoreCase)) &&
                  !realMaps.Any(map => map.RawId.StartsWith("koth_", StringComparison.OrdinalIgnoreCase) ||
                                       map.RawId.StartsWith("ctf_", StringComparison.OrdinalIgnoreCase)) &&
                  !realMaps.Any(map => map.LocalPath.Contains("workshop\\content\\730", StringComparison.OrdinalIgnoreCase)),
                "real: real CSS test maps included, no other Source games or duplicate Workshop VPK in game list");
            Check(realMaps.Where(map => map.Game == "css").All(map => PathStandard.Key(map.LocalPath).StartsWith(PathStandard.Key(realCss.MapsDir), StringComparison.Ordinal) ||
                                                                     PathStandard.Key(map.LocalPath).StartsWith(PathStandard.Key(realCss.DownloadMapsDir), StringComparison.Ordinal)),
                "real: every CSS map comes from cstrike\\maps or cstrike\\download\\maps");
            Check(realMaps.Count(map => map.Game == "css") >= 20 && realMaps.Count(map => map.Game == "csgo") >= 20 &&
                  realMaps.Count(map => map.Game == "cs2") >= 20, "real: all three games have their maps in the list");
            // Канонические имена документов не сталкиваются у одинаковых имён карт разных игр.
            var cssInfo = realMaps.First(map => map.Id == "css:cs_assault");
            var csgoInfo = realMaps.First(map => map.Id == "csgo:cs_assault");
            Check(!string.Equals(GameMapLibrary.InfoPath(cssInfo, realMeta), GameMapLibrary.InfoPath(csgoInfo, realMeta), StringComparison.OrdinalIgnoreCase),
                "real: niceslop_info names are unique for same raw name in CSS and CS:GO");
        }
    }

    /// <summary>Перенос длинных путей: без потери символов, дублей и обрезки в узкой ширине.</summary>
    private static void TestTextWrapping()
    {
        using var font = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
        string path = @"C:\Users\Пользователь\AppData\Roaming\Очень длинная папка с пробелами\" +
                      string.Join("\\", Enumerable.Repeat("очень_длинный_сегмент_без_пробелов", 12)) + @"\ze_test_map.bsp";
        string line = "Расположение файла: " + path;
        foreach (int width in new[] { 260, 320, 391, 530, 600 })
        {
            string wrapped = TextWrap.WrapForWidth(line, font, width);
            var lines = wrapped.Split('\n');
            Check(lines.Length > 1, "wrap: long path splits into lines at width " + width);
            Check(string.Concat(lines) == line, "wrap: no characters lost or duplicated at width " + width);
            Check(lines.All(part => TextWrap.MeasureWidth(part, font) <= width), "wrap: every line fits width " + width);
            Check(wrapped.Replace("\n", "").Split("Расположение файла:").Length == 2, "wrap: location label appears exactly once at width " + width);
            Check(lines.Count(part => part.Contains("Расположение файла")) == 1, "wrap: location label stays in one line at width " + width);
        }
        string noSpaces = @"C:\" + string.Join("\\", Enumerable.Repeat("безпробеловсегмент", 30)) + @"\map.bsp";
        string wrappedNoSpaces = TextWrap.WrapForWidth(noSpaces, font, 300);
        Check(wrappedNoSpaces.Split('\n').Length > 5 && wrappedNoSpaces.Replace("\n", "") == noSpaces &&
              wrappedNoSpaces.Split('\n').All(part => TextWrap.MeasureWidth(part, font) <= 300),
            "wrap: long path without spaces breaks by characters and fits narrow width");
        string cyrillicSpaces = "Расположение файла: E:\\Библиотека Steam\\общие\\Counter-Strike Global Offensive\\game\\csgo\\maps\\de_mirage.vpk";
        string wrappedSpaces = TextWrap.WrapForWidth(cyrillicSpaces, font, 310);
        Check(wrappedSpaces.Split('\n').Length > 1 && wrappedSpaces.Replace("\n", "") == cyrillicSpaces &&
              wrappedSpaces.Split('\n').All(part => TextWrap.MeasureWidth(part, font) <= 310),
            "wrap: Cyrillic and spaces path fits narrow width without truncation");
        Equal(TextWrap.WrapForWidth("короткий путь", font, 391), "короткий путь", "wrap: short text unchanged");
        Check(TextWrap.WrapForWidth("строка 1\nстрока 2", font, 391) == "строка 1\nстрока 2", "wrap: existing newlines preserved");
        string tall = string.Concat(Enumerable.Repeat("расположение ", 40));
        Check(TextRenderer.MeasureText(TextWrap.WrapForWidth(tall, font, 300), font, new Size(300, int.MaxValue),
                  TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl).Height >
              TextRenderer.MeasureText("коротко", font).Height * 3, "wrap: measured height grows for long path");
    }

    /// <summary>Эмодзи в кнопке группы: сегменты по графемам, шрифт Segoe UI Emoji и реальная отрисовка.</summary>
    private static void TestEmojiRendering()
    {
        Check(EmojiText.EmojiFontAvailable, "emoji: Segoe UI Emoji installed for fallback");
        // Цветной рендер: GDI рисует Segoe UI Emoji только монохромным контуром, а флаг -
        // буквами RU. Векторные слои шрифта должны давать настоящие цветные значки.
        var colorFire = ColorEmoji.Render("🔥", 24);
        var colorFamily = ColorEmoji.Render("👨‍👩‍👧‍👦", 24);
        var colorFlag = ColorEmoji.Render("🇷🇺", 24);
        var colorThumb = ColorEmoji.Render("👍🏽", 24);
        Check(colorFire is not null && colorFire.Width is > 20 and < 50 && colorFire.Height is > 20 and < 50,
            "emoji color: ordinary fire rendered to a compact bitmap");
        Check(colorFamily is not null && colorFamily.Width > colorFire!.Width && colorFamily.Width < 90 &&
              colorFamily.Height is > 20 and < 50,
            "emoji color: ZWJ family rendered as one wider colored sequence");
        Check(colorFlag is not null && colorFlag.Width < 60 && colorFlag.Height < 50,
            "emoji color: flag stays a compact bitmap instead of huge coordinates or letters RU");
        Check(colorThumb is not null && colorThumb.Width is > 20 and < 50,
            "emoji color: thumbs up with medium skin tone rendered");
        bool HasColor(EmojiRaster? raster, Func<int, int, int, bool> match)
        {
            if (raster is null)
            {
                return false;
            }
            for (int i = 0; i + 3 < raster.Pixels.Length; i += 4)
            {
                int b = raster.Pixels[i], g = raster.Pixels[i + 1], r = raster.Pixels[i + 2], a = raster.Pixels[i + 3];
                if (a > 200 && match(r, g, b))
                {
                    return true;
                }
            }
            return false;
        }
        Check(HasColor(colorFire, (r, g, b) => r > 180 && g > 50 && g < 180 && b < 80),
            "emoji color: fire bitmap has orange pixels, not just monochrome outline");
        Check(HasColor(colorFlag, (r, g, b) => r > 170 && g < 100 && b < 110) &&
              HasColor(colorFlag, (r, g, b) => b > 140 && r < 100) &&
              HasColor(colorFlag, (r, g, b) => r > 220 && g > 220 && b > 220),
            "emoji color: Russian flag bitmap contains red, blue and white bands");
        var flagCacheField = typeof(ColorEmoji).GetField("FlagCache", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        object? flagLazy = flagCacheField?.GetValue(null);
        object? flagDictionary = flagLazy?.GetType().GetProperty("Value")?.GetValue(flagLazy);
        Check(flagDictionary is System.Collections.IDictionary map && map.Count == 258,
            "emoji color: embedded pre-rendered atlas holds all 258 colored flags");
        var colorJapan = ColorEmoji.Render("🇯🇵", 24);
        Check(colorJapan is not null && colorJapan.Width is > 20 and < 60 && colorJapan.Height is > 20 and < 50 &&
              HasColor(colorJapan, (r, g, b) => r > 180 && g < 100 && b < 100) &&
              HasColor(colorJapan, (r, g, b) => r > 220 && g > 220 && b > 220),
            "emoji color: pre-rendered Japanese flag scales to requested size and keeps red and white colors");
        Check(HasColor(colorThumb, (r, g, b) => r > 150 && g > 80 && g < 190 && b > 50 && b < 170 && r > b + 25),
            "emoji color: skin-toned thumb has actual skin color");
        Check(HasColor(colorFamily, (r, g, b) => r > 180 && g > 120 && b < 120),
            "emoji color: family bitmap contains colored faces");
        Check(EmojiText.ContainsEmoji("🔥 ZE 🚀 👨‍👩‍👧‍👦 👍🏽 🇷🇺"), "emoji: detection of emoji group name");
        Check(!EmojiText.ContainsEmoji("Обычная группа ZE карты"), "emoji: plain text not treated as emoji");
        Equal(EmojiText.Segments("👨‍👩‍👧‍👦").Count, 1, "emoji: ZWJ family stays one grapheme segment");
        Check(EmojiText.Segments("👨‍👩‍👧‍👦")[0].Emoji, "emoji: ZWJ family uses emoji font");
        Equal(EmojiText.Segments("👍🏽").Count, 1, "emoji: skin tone stays one grapheme segment");
        Equal(EmojiText.Segments("🇷🇺").Count, 1, "emoji: flag stays one grapheme segment");
        var mixed = EmojiText.Segments("🔥 ZE 🚀 👨‍👩‍👧‍👦 👍🏽 🇷🇺");
        Equal(mixed.Count(segment => segment.Emoji), 5, "emoji: five emoji segments including flag, skin tone and family");
        Check(mixed.Where(segment => !segment.Emoji).All(segment => !segment.Text.Contains("🔥")), "emoji: plain segments contain no emoji");
        Check(!ReferenceEquals(EmojiText.EmojiFont(Theme.Body), Theme.Body), "emoji: fallback font differs from base Segoe UI");
        using var form = new Form();
        var button = new FlatButton("🔥 ZE 🚀 👨‍👩‍👧‍👦 👍🏽 🇷🇺 (3)", FlatButtonKind.Group) { Size = new Size(204, 38), Location = new Point(4, 4) };
        form.Controls.Add(button);
        _ = form.Handle;
        _ = button.Handle;
        using var bitmap = new Bitmap(212, 46);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Black);
            var paint = typeof(FlatButton).GetMethod("OnPaint", BindingFlags.Instance | BindingFlags.NonPublic);
            Check(paint is not null, "emoji: FlatButton.OnPaint available");
            paint?.Invoke(button, new object[] { new PaintEventArgs(graphics, new Rectangle(0, 0, 204, 38)) });
        }
        int drawn = 0;
        int background = Theme.Head.ToArgb();
        for (int y = 0; y < button.Height; y++)
        {
            for (int x = 0; x < button.Width; x++)
            {
                if (bitmap.GetPixel(x, y).ToArgb() != background)
                {
                    drawn++;
                }
            }
        }
        Check(drawn > 100, "emoji: group button with mixed text paints visible glyphs (" + drawn + " pixels)");
        button.Dispose();
    }

    /// <summary>
    /// Кэш тяжёлой проверки VPK по пути, размеру и mtime, отмена, прогресс, журнал корней
    /// и понятные ошибки доступа к занятым файлам и к папке профиля карт.
    /// </summary>
    private static void TestScanCacheAndErrors(string tempRoot)
    {
        string root = Path.Combine(_scratch, "scan-cache");
        var paths = RuntimePaths.Discover(Path.Combine(root, "profile"));
        string personal = Path.Combine(root, "personal");
        Directory.CreateDirectory(personal);
        string vpk = Path.Combine(personal, "kz_cached.vpk");
        File.WriteAllBytes(vpk, BuildVpk(("maps", "kz_cached", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        // 1. Недоступный корень не пропадает молча.
        string missingRoot = Path.Combine(root, "нет такого диска", "maps");
        var missing = GameMapLibrary.ScanDetailed(new GameScanOptions
        {
            KnownInstalls = new List<GameMapFolder>(), ExtraRoots = new[] { missingRoot }, MetaBase = paths.Base,
        });
        Check(missing.Issues.Any(issue => issue.Kind == "root" && issue.Path == PathStandard.NormalizeExisting(missingRoot) &&
              issue.Reason.Contains("не найдена")), "scan errors: missing root returned with reason");
        Check(missing.RootsChecked.Contains(PathStandard.NormalizeExisting(missingRoot)), "scan log: missing root recorded as checked");

        // 2. Первый проход разбирает VPK, второй берёт результат из кэша и не открывает файл.
        var progress = new List<GameScanProgress>();
        var logs = new List<string>();
        var first = GameMapLibrary.ScanDetailed(new GameScanOptions
        {
            KnownInstalls = new List<GameMapFolder>(), ExtraRoots = new[] { personal }, MetaBase = paths.Base,
            Progress = progress.Add, Log = logs.Add,
            VpkCache = new Dictionary<string, VpkProbeCache>(StringComparer.OrdinalIgnoreCase),
        });
        Check(first.Maps.Any(map => map.Id == "cs2:kz_cached") && first.CacheHits == 0 &&
              first.VpkProbes.ContainsKey(PathStandard.Key(vpk)), "scan cache: first pass probes VPK and stores result");
        Check(progress.Count > 0 && progress[^1].FilesChecked >= 1 && progress[^1].MapsFound >= 1,
            "scan progress: callback reports checked files and found maps");
        Check(logs.Any(line => line.Contains("проверяю корень") && line.Contains(personal)) &&
              logs.Any(line => line.Contains("корень " + personal) && line.Contains("файлов 1")),
            "scan log: checked root and summary written to journal");
        Check(first.RootLogs.Any(entry => entry.Contains("корень " + personal) && entry.Contains("файлов 1")) &&
              first.RootsChecked.Contains(personal), "scan log: root results returned to caller");

        GameScanResult second;
        using (var lockVpk = new FileStream(vpk, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            second = GameMapLibrary.ScanDetailed(new GameScanOptions
            {
                KnownInstalls = new List<GameMapFolder>(), ExtraRoots = new[] { personal }, MetaBase = paths.Base,
                VpkCache = first.VpkProbes,
            });
        }
        Check(second.Maps.Any(map => map.Id == "cs2:kz_cached" && map.Mode == "KZ_BHOP"), "scan cache: unchanged locked VPK still listed from cache");
        Check(second.CacheHits == 1 && second.Issues.Count == 0, "scan cache: hit by path, size and mtime without reopening VPK");
        // 3. Изменение mtime сбрасывает кэш и заставляет проверить файл заново.
        File.SetLastWriteTimeUtc(vpk, DateTime.UtcNow.AddMinutes(3));
        var third = GameMapLibrary.ScanDetailed(new GameScanOptions
        {
            KnownInstalls = new List<GameMapFolder>(), ExtraRoots = new[] { personal }, MetaBase = paths.Base,
            VpkCache = second.VpkProbes,
        });
        Check(third.CacheHits == 0 && third.Maps.Any(map => map.Id == "cs2:kz_cached") &&
              third.VpkProbes[PathStandard.Key(vpk)].MtimeTicks != first.VpkProbes[PathStandard.Key(vpk)].MtimeTicks,
            "scan cache: changed mtime invalidates cached probe");
        // 4. Отмена: проход останавливается, возвращает Cancelled и пишет об отмене в журнал.
        using (var cancelSource = new CancellationTokenSource())
        {
            var cancelled = GameMapLibrary.ScanDetailed(new GameScanOptions
            {
                KnownInstalls = new List<GameMapFolder>(), ExtraRoots = new[] { personal }, MetaBase = paths.Base,
                Cancellation = cancelSource.Token,
                Progress = item => { if (item.FilesChecked >= 1) cancelSource.Cancel(); },
                VpkCache = third.VpkProbes,
            });
            Check(cancelled.Cancelled && cancelled.RootLogs.Any(line => line.Contains("отменён")),
                "scan cancel: progress cancellation stops scan and is reported");
        }
        using (var preCancelled = new CancellationTokenSource())
        {
            preCancelled.Cancel();
            var stopped = GameMapLibrary.ScanDetailed(new GameScanOptions
            {
                KnownInstalls = new List<GameMapFolder>(), ExtraRoots = new[] { personal }, MetaBase = paths.Base,
                Cancellation = preCancelled.Token,
            });
            Check(stopped.Cancelled && stopped.Maps.Count == 0, "scan cancel: pre-cancelled token finds nothing and does not throw");
        }

        // 5. Занятый BSP в установленной игре: карточка с причиной и ошибка в результате.
        string cssDir = Path.Combine(root, "Counter-Strike Source");
        string cssMaps = Path.Combine(cssDir, "cstrike", "maps");
        Directory.CreateDirectory(cssMaps);
        string lockedBsp = Path.Combine(cssMaps, "ze_locked.bsp");
        MakeTestBsp(lockedBsp, 20);
        var cssInstall = new GameMapFolder { Game = MapGames.Css, MapsDir = cssMaps, GameDir = cssDir, AppId = "240" };
        GameScanResult busyScan;
        using (var lockBsp = new FileStream(lockedBsp, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            busyScan = GameMapLibrary.ScanDetailed(new GameScanOptions
            {
                KnownInstalls = new List<GameMapFolder> { cssInstall }, MetaBase = paths.Base,
                ExtraRoots = Array.Empty<string>(),
            });
        }
        var busyMap = busyScan.Maps.FirstOrDefault(map => map.Id == "css:ze_locked");
        Check(busyScan.Issues.Any(issue => issue.Path.EndsWith("ze_locked.bsp", StringComparison.OrdinalIgnoreCase) &&
              issue.Reason.Contains("BSP не читается") && issue.MapId == "css:ze_locked"),
            "scan errors: busy BSP returned as scan issue with map id");
        Check(busyMap is not null && !busyMap.Installed && busyMap.ScanErrors.Count > 0 &&
              busyMap.ScanErrors[0].Contains("BSP не читается"), "scan errors: busy BSP card carries the reason");
        var afterUnlock = GameMapLibrary.ScanDetailed(new GameScanOptions
        {
            KnownInstalls = new List<GameMapFolder> { cssInstall }, MetaBase = paths.Base, ExtraRoots = Array.Empty<string>(),
        });
        var freeMap = afterUnlock.Maps.FirstOrDefault(map => map.Id == "css:ze_locked");
        Check(afterUnlock.Issues.Count == 0 && freeMap is not null && freeMap.Installed && freeMap.ScanErrors.Count == 0,
            "scan errors: unlocked BSP scans cleanly on next pass");

        // 6. Занятый VPK Workshop: ошибка не скрывается и попадает в запись сканирования.
        string workshopFolder = Path.Combine(root, "workshop", "3070290099");
        Directory.CreateDirectory(workshopFolder);
        string workshopVpk = Path.Combine(workshopFolder, "ze_busy.vpk");
        File.WriteAllBytes(workshopVpk, BuildVpk(("maps", "ze_busy", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        LocalRecord? busyRecord;
        using (var lockWorkshopVpk = new FileStream(workshopVpk, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            busyRecord = CoreLib.InspectFolder(workshopFolder, "3070290099", force: true);
        }
        Check(busyRecord is not null && busyRecord.ScanErrors.Count > 0 &&
              busyRecord.ScanErrors.Any(error => error.Contains("занят или недоступен")),
            "scan errors: busy Workshop VPK returns reason in record");
        var cleanRecord = CoreLib.InspectFolder(workshopFolder, "3070290099", force: true);
        Check(cleanRecord is not null && cleanRecord.ScanErrors.Count == 0 && cleanRecord.Reused == false,
            "scan errors: Workshop VPK scans cleanly after unlock");
        var reusedRecord = CoreLib.InspectFolder(workshopFolder, "3070290099", prior: cleanRecord);
        Check(reusedRecord is not null && reusedRecord.Reused, "scan cache: unchanged Workshop folder still reused");

        // 6а. Установленные VPK: повреждённый и занятый файлы не пропадают молча, а
        // неизменившийся исправный VPK из кэша не открывается повторно.
        string realLikeCs2 = Path.Combine(root, "Counter-Strike Global Offensive");
        string realLikeMaps = Path.Combine(realLikeCs2, "game", "csgo", "maps");
        string realLikeAddonMaps = Path.Combine(realLikeCs2, "game", "csgo_addons", "local_addon", "maps");
        Directory.CreateDirectory(realLikeMaps);
        Directory.CreateDirectory(realLikeAddonMaps);
        string goodInstalled = Path.Combine(realLikeMaps, "de_good.vpk");
        string brokenInstalled = Path.Combine(realLikeMaps, "de_broken.vpk");
        string lockedAddon = Path.Combine(realLikeAddonMaps, "ze_locked_addon.vpk");
        File.WriteAllBytes(goodInstalled, BuildVpk(("maps", "de_good", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        File.WriteAllBytes(brokenInstalled, Encoding.ASCII.GetBytes("this is not a VPK archive"));
        File.WriteAllBytes(lockedAddon, BuildVpk(("maps", "ze_locked_addon", "vmap_c", Encoding.UTF8.GetBytes("world"))));
        var cs2LikeInstall = new GameMapFolder { Game = MapGames.Cs2, GameDir = realLikeCs2, MapsDir = realLikeMaps, AppId = "730" };
        GameScanResult installedVpkScan;
        using (var lockAddon = new FileStream(lockedAddon, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            installedVpkScan = GameMapLibrary.ScanDetailed(new GameScanOptions
            {
                KnownInstalls = new List<GameMapFolder> { cs2LikeInstall }, MetaBase = paths.Base,
                ExtraRoots = Array.Empty<string>(), VpkCache = new Dictionary<string, VpkProbeCache>(StringComparer.OrdinalIgnoreCase),
            });
        }
        var goodInstalledMap = installedVpkScan.Maps.FirstOrDefault(map => map.Id == "cs2:de_good");
        var brokenInstalledMap = installedVpkScan.Maps.FirstOrDefault(map => map.Id == "cs2:de_broken");
        var lockedAddonMap = installedVpkScan.Maps.FirstOrDefault(map => map.Id == "cs2:ze_locked_addon");
        Check(goodInstalledMap is not null && goodInstalledMap.Installed && goodInstalledMap.Builtin && goodInstalledMap.Game == "cs2",
            "installed VPK: valid core archive probed and listed as builtin CS2");
        Check(installedVpkScan.Issues.Any(issue => issue.Path == brokenInstalled && issue.Kind == "read" &&
              issue.Reason.Contains("VPK не читается") && issue.MapId == "cs2:de_broken"),
            "installed VPK: corrupt archive returned as scan issue with map id");
        Check(brokenInstalledMap is not null && !brokenInstalledMap.Installed && !brokenInstalledMap.HasVpk &&
              brokenInstalledMap.ScanErrors.Any(error => error.Contains("VPK не читается")),
            "installed VPK: corrupt archive card carries the reason");
        Check(installedVpkScan.Issues.Any(issue => issue.Path == lockedAddon && issue.Kind == "read" &&
              issue.Reason.Contains("VPK не читается") && issue.MapId == "cs2:ze_locked_addon"),
            "installed VPK: busy addon archive returned as scan issue with map id");
        Check(lockedAddonMap is not null && !lockedAddonMap.Installed && lockedAddonMap.ScanErrors.Count > 0,
            "installed VPK: busy addon card carries the reason");
        Check(installedVpkScan.VpkProbes.ContainsKey(PathStandard.Key(goodInstalled)) &&
              installedVpkScan.VpkProbes[PathStandard.Key(goodInstalled)].Valid,
            "installed VPK: probe result cached by path, size and mtime");
        GameScanResult cachedInstalledScan;
        using (var lockGood = new FileStream(goodInstalled, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            cachedInstalledScan = GameMapLibrary.ScanDetailed(new GameScanOptions
            {
                KnownInstalls = new List<GameMapFolder> { cs2LikeInstall }, MetaBase = paths.Base,
                ExtraRoots = Array.Empty<string>(), VpkCache = installedVpkScan.VpkProbes,
            });
        }
        Check(cachedInstalledScan.Maps.Any(map => map.Id == "cs2:de_good" && map.Installed && map.Builtin) &&
              cachedInstalledScan.CacheHits >= 1 &&
              !cachedInstalledScan.Issues.Any(issue => issue.Path == goodInstalled),
            "installed VPK: unchanged locked archive is reused from cache without reopening");
        var unlockedInstalled = GameMapLibrary.ScanDetailed(new GameScanOptions
        {
            KnownInstalls = new List<GameMapFolder> { cs2LikeInstall }, MetaBase = paths.Base,
            ExtraRoots = Array.Empty<string>(), VpkCache = cachedInstalledScan.VpkProbes,
        });
        Check(unlockedInstalled.Maps.FirstOrDefault(map => map.Id == "cs2:ze_locked_addon") is { Installed: true, Builtin: false, ScanErrors.Count: 0 } &&
              !unlockedInstalled.Issues.Any(issue => issue.Path == lockedAddon),
            "installed VPK: previously busy addon becomes a clean personal card after unlock");

        // 7. Папка профиля карт занята файлом: ошибка чтения и записи niceslop_info видна.
        var blockedPaths = RuntimePaths.Discover(Path.Combine(root, "blocked-profile"));
        File.WriteAllText(blockedPaths.MapsDir, "not a directory");
        var blockedState = Storage.LoadState(blockedPaths);
        Check(blockedState.LoadIssues.Any(issue => issue.Contains("Папка профиля карт недоступна") && issue.Contains(blockedPaths.MapsDir)),
            "profile errors: blocked maps folder reported in load issues");
        var blockedMap = CoreLib.NewMap("css:blocked");
        blockedMap.Game = MapGames.Css;
        blockedMap.RawId = "blocked";
        Check(!Storage.SaveMapInfo(blockedMap, blockedPaths) && blockedMap.InfoError.Contains("не удалось записать") &&
              blockedMap.InfoError.Contains("niceslop_info_css_blocked"),
            "profile errors: failed niceslop_info write returns clear reason on map");
    }

    /// <summary>
    /// Архив Source 1 из веб-каталога: только BSP и одноимённые sidecar-файлы, сторожевая
    /// проверка версии, резервные копии, откат и метаданные для реальных CSS/CS:GO установок.
    /// </summary>
    private static void TestSource1ArchiveInstall(string tempRoot)
    {
        string root = Path.Combine(_scratch, "source1-archive");
        var paths = RuntimePaths.Discover(Path.Combine(root, "profile"));
        string cssDir = Path.Combine(root, "Counter-Strike Source");
        string cssMaps = Path.Combine(cssDir, "cstrike", "maps");
        string csgoDir = Path.Combine(root, "csgo legacy");
        string csgoMaps = Path.Combine(csgoDir, "csgo", "maps");
        Directory.CreateDirectory(cssMaps);
        Directory.CreateDirectory(csgoMaps);
        var cssInstall = new GameMapFolder { Game = MapGames.Css, MapsDir = cssMaps, GameDir = cssDir, AppId = "240" };
        var csgoInstall = new GameMapFolder { Game = MapGames.Csgo, MapsDir = csgoMaps, GameDir = csgoDir, AppId = "4465480" };
        string BuildZip(string name, Action<string> fill)
        {
            string content = Path.Combine(root, "zip-" + name);
            Directory.CreateDirectory(content);
            fill(content);
            string zip = Path.Combine(root, name + ".zip");
            if (File.Exists(zip)) File.Delete(zip);
            ZipFile.CreateFromDirectory(content, zip);
            return zip;
        }
        // Существующая старая версия должна попасть в резервную копию.
        File.WriteAllText(Path.Combine(cssMaps, "mg_web_arena.bsp"), "OLD WEB BSP");
        File.WriteAllText(Path.Combine(cssMaps, "mg_web_arena.nav"), "OLD WEB NAV");
        string cssZip = BuildZip("css_web", dir =>
        {
            MakeTestBsp(Path.Combine(dir, "mg_web_arena.bsp"), 20);
            foreach (var sidecar in new[] { ".nav", ".txt", ".jpg", ".png", ".kv", ".cache" })
            {
                File.WriteAllText(Path.Combine(dir, "mg_web_arena" + sidecar), "web sidecar " + sidecar);
            }
            File.WriteAllText(Path.Combine(dir, "readme.txt"), "unrelated archive file");
            File.WriteAllText(Path.Combine(dir, "other_map.nav"), "unrelated nav");
            MakeTestBsp(Path.Combine(dir, "wrong_game.bsp"), 21);
        });
        // Убираем чужую версию из CSS-архива: она сделала бы весь архив неверным.
        string goodCssZip = BuildZip("css_good", dir =>
        {
            MakeTestBsp(Path.Combine(dir, "mg_web_arena.bsp"), 20);
            foreach (var sidecar in new[] { ".nav", ".txt", ".jpg", ".png", ".kv", ".cache" })
            {
                File.WriteAllText(Path.Combine(dir, "mg_web_arena" + sidecar), "web sidecar " + sidecar);
            }
            File.WriteAllText(Path.Combine(dir, "readme.txt"), "unrelated archive file");
            File.WriteAllText(Path.Combine(dir, "other_map.nav"), "unrelated nav");
        });
        _ = cssZip;
        var cssEntry = new CloudEntry
        {
            Source = "web", Game = "css", Name = "css_good.zip", Title = "Web Arena", Author = "WebMapper",
            Tags = "mg coop", Mode = "COOP", Url = "https://example.org/css_good.zip",
        };
        var cssOutcome = Source1WebInstaller.InstallArchive(goodCssZip, MapGames.Css, cssInstall, paths, cssEntry);
        Check(cssOutcome.Ok && cssOutcome.Maps.Count == 1 && cssOutcome.Maps[0].Id == "css:mg_web_arena",
            "web archive CSS: installed and returned map metadata");
        if (cssOutcome.Ok)
        {
            Check(File.Exists(Path.Combine(cssMaps, "mg_web_arena.bsp")) && File.ReadAllText(Path.Combine(cssMaps, "mg_web_arena.nav")) == "web sidecar .nav",
                "web archive CSS: BSP and sidecar installed into cstrike\\maps");
            Check(new[] { ".txt", ".jpg", ".png", ".kv", ".cache" }.All(ext => File.Exists(Path.Combine(cssMaps, "mg_web_arena" + ext))),
                "web archive CSS: all same-name sidecar extensions copied");
            Check(!File.Exists(Path.Combine(cssMaps, "readme.txt")) && !File.Exists(Path.Combine(cssMaps, "other_map.nav")),
                "web archive CSS: unrelated archive files not installed");
            Check(cssOutcome.Backups.Count == 2 && cssOutcome.Backups.Any(file => File.ReadAllText(file) == "OLD WEB BSP") &&
                  cssOutcome.Backups.Any(file => File.ReadAllText(file) == "OLD WEB NAV") && cssOutcome.Backups.All(File.Exists),
                "web archive CSS: existing files backed up in profile");
            var webMap = cssOutcome.Maps[0];
            Check(!webMap.Builtin && webMap.DownloadSource == "web" && webMap.Title == "Web Arena" && webMap.Author == "WebMapper" &&
                  webMap.Mode == "MG_COOP" && PathStandard.Key(webMap.LocalPath) == PathStandard.Key(Path.Combine(cssMaps, "mg_web_arena.bsp")),
                "web archive CSS: metadata saved, legacy COOP mode migrated to MG_COOP");
            var loaded = Storage.LoadState(paths);
            Check(loaded.Maps.TryGetValue("css:mg_web_arena", out var restored) && !restored.Builtin && restored.DownloadSource == "web" &&
                  restored.Title == "Web Arena" && restored.Mode == "MG_COOP" && restored.Installed,
                "web archive CSS: canonical metadata survives restart");
            var rescan = GameMapLibrary.ScanDetailed(new GameScanOptions
            {
                KnownInstalls = new List<GameMapFolder> { cssInstall }, MetaBase = paths.Base, ExtraRoots = Array.Empty<string>(),
            });
            var scanned = rescan.Maps.FirstOrDefault(map => map.Id == "css:mg_web_arena");
            Check(scanned is not null && !scanned.Builtin && scanned.DownloadSource == "web" && scanned.Installed,
                "web archive CSS: installed web map stays personal after rescan");
        }
        // Неверная версия BSP: отказ до копирования, папка игры не изменена.
        string wrongZip = BuildZip("wrong_version", dir =>
        {
            MakeTestBsp(Path.Combine(dir, "mg_wrong.bsp"), 21);
            File.WriteAllText(Path.Combine(dir, "mg_wrong.nav"), "wrong nav");
        });
        var wrong = Source1WebInstaller.InstallArchive(wrongZip, MapGames.Css, cssInstall, paths,
            new CloudEntry { Source = "web", Game = "css", Name = "wrong_version.zip" });
        Check(!wrong.Ok && wrong.Error.Contains("не подходит для CS:S") && wrong.InstalledFiles.Count == 0 &&
              !File.Exists(Path.Combine(cssMaps, "mg_wrong.bsp")) && !File.Exists(Path.Combine(cssMaps, "mg_wrong.nav")),
            "web archive CSS: BSP of wrong version rejected without touching game folder");
        string zipWithoutBsp = BuildZip("no_bsp", dir =>
        {
            File.WriteAllText(Path.Combine(dir, "only_readme.txt"), "no maps");
            File.WriteAllText(Path.Combine(dir, "mg_no_bsp.nav"), "no bsp");
        });
        var noBsp = Source1WebInstaller.InstallArchive(zipWithoutBsp, MapGames.Css, cssInstall, paths,
            new CloudEntry { Source = "web", Game = "css", Name = "no_bsp.zip" });
        Check(!noBsp.Ok && noBsp.Error.Contains("нет BSP") && !File.Exists(Path.Combine(cssMaps, "mg_no_bsp.nav")),
            "web archive CSS: archive without BSP rejected and sidecar not copied");
        // CS:GO: своя версия 21, свой App ID и режим из старого ключа KZ.
        string csgoZip = BuildZip("csgo_web", dir =>
        {
            MakeTestBsp(Path.Combine(dir, "kz_web_go.bsp"), 21);
            File.WriteAllText(Path.Combine(dir, "kz_web_go.nav"), "go nav");
            File.WriteAllText(Path.Combine(dir, "kz_web_go.txt"), "go txt");
        });
        var csgoEntry = new CloudEntry { Source = "web", Game = "csgo", Name = "csgo_web.zip", Title = "GO KZ", Mode = "KZ" };
        var csgoOutcome = Source1WebInstaller.InstallArchive(csgoZip, MapGames.Csgo, csgoInstall, paths, csgoEntry);
        Check(csgoOutcome.Ok && csgoOutcome.Maps.Count == 1 && csgoOutcome.Maps[0].Id == "csgo:kz_web_go" &&
              csgoOutcome.Maps[0].Mode == "KZ_BHOP" && csgoOutcome.Maps[0].DownloadSource == "web" && !csgoOutcome.Maps[0].Builtin &&
              File.Exists(Path.Combine(csgoMaps, "kz_web_go.bsp")) && File.Exists(Path.Combine(csgoMaps, "kz_web_go.nav")) &&
              File.Exists(Path.Combine(csgoMaps, "kz_web_go.txt")),
            "web archive CS:GO: BSP v21, sidecars and legacy KZ -> KZ_BHOP in csgo\\maps");
        // Откат архива: второй файл занят, основной возвращается к старой версии.
        string rbMain = Path.Combine(cssMaps, "ze_web_rb.bsp");
        string rbNav = Path.Combine(cssMaps, "ze_web_rb.nav");
        File.WriteAllText(rbMain, "OLD WEB RB MAIN");
        File.WriteAllText(rbNav, "OLD WEB RB NAV");
        string rbZip = BuildZip("web_rollback", dir =>
        {
            MakeTestBsp(Path.Combine(dir, "ze_web_rb.bsp"), 20);
            File.WriteAllText(Path.Combine(dir, "ze_web_rb.nav"), "NEW WEB RB NAV");
        });
        InstallOutcome rbOutcome;
        using (var lockNav = new FileStream(rbNav, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            rbOutcome = Source1WebInstaller.InstallArchive(rbZip, MapGames.Css, cssInstall, paths,
                new CloudEntry { Source = "web", Game = "css", Name = "web_rollback.zip" });
        }
        Check(!rbOutcome.Ok && rbOutcome.RolledBack && File.ReadAllText(rbMain) == "OLD WEB RB MAIN" &&
              File.ReadAllText(rbNav) == "OLD WEB RB NAV" && rbOutcome.Error.Length > 0,
            "web archive CSS: failure on busy file rolls back the archive install");
    }
    /// <summary>Проверяет отрисовку виртуального списка и плиток без показа окна.</summary>
    /// <summary>Проверяет новые правила показа: ID, тексты окон, центрирование полей ввода.</summary>
    private static void TestDisplayAndInputRules()
    {
        string root = Path.Combine(_scratch, "display-rules");
        string cs2Dir = Path.Combine(root, "Counter-Strike Global Offensive");
        string cs2Maps = Path.Combine(cs2Dir, "game", "csgo", "maps");
        var installs = new[] { new GameMapFolder { Game = MapGames.Cs2, GameDir = cs2Dir, MapsDir = cs2Maps, AppId = "730" } };
        var workshop = CoreLib.NewMap("3070290043");
        workshop.Game = MapGames.Cs2;
        workshop.LocalKind = "workshop";
        Check(MapGames.HasAddonId(workshop, installs), "display: Workshop number is a visible addon ID");
        var cs2Core = CoreLib.NewMap("cs2:de_mirage");
        cs2Core.Game = MapGames.Cs2;
        cs2Core.RawId = "de_mirage";
        cs2Core.LocalKind = "core-vpk";
        cs2Core.LocalPath = Path.Combine(cs2Maps, "de_mirage.vpk");
        cs2Core.Installed = true;
        Check(MapGames.HasAddonId(cs2Core, installs), "display: CS2 in-game addon keeps its ID");
        var cs2Personal = CoreLib.NewMap("cs2:my_map");
        cs2Personal.Game = MapGames.Cs2;
        cs2Personal.RawId = "my_map";
        cs2Personal.LocalKind = "vpk-file";
        cs2Personal.LocalPath = Path.Combine(root, "personal", "my_map.vpk");
        cs2Personal.Installed = true;
        Check(!MapGames.HasAddonId(cs2Personal, installs), "display: personal VPK outside the game hides pseudo ID");
        var css = CoreLib.NewMap("css:ze_silent_hill_v3_0");
        css.Game = MapGames.Css;
        css.LocalKind = "bsp-file";
        css.LocalPath = @"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Source\cstrike\download\maps\ze_silent_hill_v3_0.bsp";
        css.Installed = true;
        Check(!MapGames.HasAddonId(css, installs), "display: CSS BSP hides pseudo ID");
        var csgo = CoreLib.NewMap("csgo:de_dust2");
        csgo.Game = MapGames.Csgo;
        csgo.LocalKind = "core-bsp";
        csgo.LocalPath = @"C:\Program Files (x86)\Steam\steamapps\common\csgo legacy\csgo\maps\de_dust2.bsp";
        csgo.Installed = true;
        csgo.Builtin = true;
        Check(!MapGames.HasAddonId(csgo, installs), "display: CS:GO BSP hides pseudo ID");

        string ruAbout = Languages.Tr("ru", "about_text");
        string enAbout = Languages.Tr("en", "about_text");
        Check(ruAbout.Contains("NiceSlop: map manager - менеджер карт для CS2, CS:GO и CS:S.") &&
              enAbout.Contains("NiceSlop: map manager - a map manager for CS2, CS:GO and CS:S."),
            "about: corrected three-game description");
        Check(ruAbout.Contains("WPF") && !ruAbout.Contains("уставшей нейронки") && !enAbout.Contains("tired neural network"),
            "about: color emoji platform listed and tired-neural phrase removed");
        string ruLicense = Languages.Tr("ru", "license_text");
        string enLicense = Languages.Tr("en", "license_text");
        Check(!ruLicense.Contains("Правообладатель") && !ruLicense.Contains("laska magic") &&
              !enLicense.Contains("Copyright holder") && enLicense.Contains("MIT License"),
            "license tab: no repeated rights-holder line, MIT notice kept");
        string ruGuide = Languages.Tr("ru", "help_guide_text");
        string enGuide = Languages.Tr("en", "help_guide_text");
        Check(!ruGuide.Contains("идут первыми") && !ruGuide.Contains("Установить в игру") &&
              !enGuide.Contains("come first") && !enGuide.Contains("Install into game"),
            "guide: removed mode-order sentence and install-into-game paragraph");
        Equal(Languages.Tr("ru", "open_root"), "Открыть папку", "settings: open-root label is Открыть папку");
        Equal(Languages.Tr("en", "open_root"), "Open folder", "settings: open-root label is Open folder");
        Check(Languages.Tr("ru", "bsp_file_names_n").Contains("BSP") && Languages.Tr("en", "bsp_file_names_n").Contains("BSP"),
            "names: BSP maps have BSP caption, not VPK");
        Check(!Languages.Tr("ru", "media_install_hint").Contains("Установи") &&
              Languages.Tr("ru", "bsp_names_n").Contains("VPK"),
            "media: VPK caption remains for VPK maps; hint no longer asks to install");

        using var host = new Form { Size = new Size(320, 100) };
        var search = new SearchBox("ze_defense", "поиск") { Location = new Point(4, 4), Size = new Size(240, 30) };
        host.Controls.Add(search);
        _ = host.Handle;
        search.PerformLayout();
        var inner = typeof(SearchBox).GetField("_inner", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(search) as TextBox;
        Check(inner is not null && inner.Left >= 9 && inner.Top >= 5 && Math.Abs(inner.Top - (search.Height - inner.Bottom)) <= 1,
            "input: search text box is vertically centered with a left inset (" + (inner is null ? "no inner" : inner.Bounds.ToString()) + ")");
    }

    private static void TestRender()
    {
        var rows = new List<MapRow>
        {
            new()
            {
                Id = "3070290043", Title = "Zombie Escape: Test Facility", ModeKey = "ZE", ModeText = "ZE",
                StatusKey = "unverified", StatusText = "Not verified", MapNameText = "ze_test_v1  +1 more",
                SizeText = "15.2 MB", Favorite = true, HasMapName = true, Installed = true,
                GameKey = MapGames.Cs2, GameText = "CS2",
            },
            new()
            {
                Id = "3070290044", Title = "Minigame: Test Arena", ModeKey = "MG_COOP", ModeText = "MG & COOP",
                StatusKey = "missing", StatusText = "Not installed", MapNameText = "ID 3070290044",
                SizeText = "3.0 MB", Favorite = false, HasMapName = false,
                GameKey = MapGames.Css, GameText = "CS:S",
            },
            new()
            {
                Id = "3070290045", Title = "Zombie Mod: Night", ModeKey = "ZM", ModeText = "ZM",
                StatusKey = "ok", StatusText = "Up to date", MapNameText = "zm_night_v1",
                SizeText = "7.5 MB", Favorite = false, HasMapName = true, Installed = true,
                GameKey = MapGames.Csgo, GameText = "CS:GO",
            },
        };
        Equal(Theme.ModeColor("ZE"), Theme.Zm, "theme: ZE is red");
        Equal(Theme.ModeColor("ZM"), Theme.Orange, "theme: ZM is orange");
        Check(Theme.ModeColor("ZE") != Theme.Accent && Theme.ModeColor("ZM") != Theme.ModeColor("ZE"),
            "theme: ZE no longer blue and differs from ZM");
        Check(Theme.GameColor(MapGames.Cs2) == Theme.GameCs2 && Theme.GameColor(MapGames.Csgo) == Theme.GameCsgo &&
              Theme.GameColor(MapGames.Css) == Theme.GameCss && Theme.GameColor(MapGames.Css) != Theme.GameColor(MapGames.Cs2),
            "theme: each game has its own label color");
        var paint = typeof(MapView).GetMethod("OnPaint", BindingFlags.Instance | BindingFlags.NonPublic);
        Check(paint is not null, "render: OnPaint found");

        using var view = new MapView { Size = new Size(1000, 620) };
        _ = view.Handle;
        view.SetRows(rows, "3070290043");
        view.SetMode(MapView.MapViewMode.List);
        var list = PaintView(view, paint!, 1000, 620);
        Check(list is not null, "render: list painted");
        if (list is not null)
        {
            var colors = SampleColors(list);
            Check(colors.Contains(Theme.Card.ToArgb()), "render: list card background");
            Check(colors.Contains(Theme.Sel.ToArgb()), "render: list selected background");
            Check(colors.Contains(Theme.Field.ToArgb()), "render: list star background");
            Check(colors.Contains(Theme.Upd.ToArgb()), "render: list unverified/favorite color");
            Check(colors.Contains(Theme.Miss.ToArgb()), "render: list missing color");
            Check(colors.Contains(Theme.Zm.ToArgb()), "render: list ZE badge uses red");
            Check(colors.Contains(Theme.GameCs2.ToArgb()), "render: list game CS2 shown in its color on the second line");
            Check(colors.Count > 30, "render: list has anti-aliased text (" + colors.Count + " colors)");
            TrySave(list, "render-list.png");
        }

        view.SetMode(MapView.MapViewMode.Grid);
        var grid = PaintView(view, paint!, 1000, 620);
        Check(grid is not null, "render: grid painted");
        if (grid is not null)
        {
            var colors = SampleColors(grid);
            Check(colors.Contains(Theme.Card.ToArgb()), "render: grid tile background");
            Check(colors.Contains(Theme.Btn.ToArgb()), "render: grid details button");
            Check(colors.Contains(Theme.Field.ToArgb()), "render: grid placeholder background");
            Check(colors.Contains(Theme.Accent.ToArgb()), "render: grid unverified color");
            Check(colors.Contains(Theme.Ok.ToArgb()), "render: grid MG_COOP mode color");
            Check(colors.Contains(Theme.Orange.ToArgb()), "render: grid ZM badge uses orange");
            Check(colors.Contains(Theme.GameCsgo.ToArgb()), "render: grid game badge is colored at bottom right");
            Check(colors.Count > 30, "render: grid has anti-aliased text (" + colors.Count + " colors)");
            TrySave(grid, "render-grid.png");
        }

        view.SetRows(Array.Empty<MapRow>(), "", true);
        view.EmptyTitle = "No maps yet";
        view.EmptySubtitle = "The list is empty.";
        view.SetMode(MapView.MapViewMode.List);
        var empty = PaintView(view, paint!, 1000, 620);
        Check(empty is not null, "render: empty state painted");
        if (empty is not null)
        {
            Check(SampleColors(empty).Count > 5, "render: empty state draws text");
            TrySave(empty, "render-empty.png");
        }

        // Узкое окно и длинная подсказка пустой группы: текст обязан переноситься
        // по словам, а не уходить одной строкой за край области списка.
        view.EmptyTitle = Languages.Tr("ru", "group_empty");
        view.EmptySubtitle = "";
        using (var narrow = new MapView { Size = new Size(360, 520) })
        {
            _ = narrow.Handle;
            narrow.SetRows(Array.Empty<MapRow>(), "", true);
            narrow.EmptyTitle = Languages.Tr("ru", "group_empty");
            narrow.EmptySubtitle = "";
            var narrowShot = PaintView(narrow, paint!, 360, 520);
            Check(narrowShot is not null && SampleColors(narrowShot).Count > 5, "render: narrow empty hint painted");
            narrow.EmptySubtitle = "";
            var measure = typeof(MapView).GetMethod("MeasureBlockHeight", BindingFlags.Instance | BindingFlags.NonPublic);
            var titleFont = typeof(MapView).GetField("FontEmptyTitle", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) as Font;
            Check(measure is not null && titleFont is not null, "render: empty text measurement available");
            if (measure is not null && titleFont is not null)
            {
                var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak;
                float wrapped = (float)measure.Invoke(narrow, new object[] { narrow.EmptyTitle, titleFont, 260f, flags })!;
                float single = (float)measure.Invoke(narrow, new object[] { "Коротко", titleFont, 1000f, flags })!;
                Check(wrapped > single * 1.8f, "render: long empty hint wraps into several lines (" + wrapped + " > " + single + ")");
            }
        }
    }

    private static Bitmap? PaintView(MapView view, MethodInfo paint, int width, int height)
    {
        try
        {
            var bitmap = new Bitmap(width, height);
            using var graphics = Graphics.FromImage(bitmap);
            var args = new PaintEventArgs(graphics, new Rectangle(0, 0, width, height));
            paint.Invoke(view, new object[] { args });
            return bitmap;
        }
        catch (Exception error)
        {
            Console.WriteLine("  render exception: " + (error.InnerException ?? error));
            return null;
        }
    }

    /// <summary>Проверяет попадания по строкам, звёздочке и кнопке плитки без участия мыши.</summary>
    private static void TestMapViewInteractions()
    {
        var rows = new List<MapRow>
        {
            new() { Id = "3070290043", Title = "First map", ModeKey = "ZE", StatusKey = "ok", StatusText = "OK",
                MapNameText = "ze_first", SizeText = "1.0 MB", Installed = true, HasMapName = true },
            new() { Id = "3070290044", Title = "Second map", ModeKey = "MG", StatusKey = "missing", StatusText = "Missing",
                MapNameText = "ID 3070290044" },
        };
        var paint = typeof(MapView).GetMethod("OnPaint", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var down = typeof(MapView).GetMethod("OnMouseDown", BindingFlags.Instance | BindingFlags.NonPublic)!;
        void Click(MapView view, int x, int y)
        {
            down.Invoke(view, new object[] { new MouseEventArgs(MouseButtons.Left, 1, x, y, 0) });
        }
        using var view = new MapView { Size = new Size(1000, 620) };
        _ = view.Handle;
        view.SetRows(rows, "3070290043");
        string selected = "", favorite = "", details = "";
        view.SelectionChanged += pid => selected = pid;
        view.FavoriteToggled += pid => favorite = pid;
        view.DetailsRequested += pid => details = pid;
        using (var frame = PaintView(view, paint, 1000, 620)) { _ = frame; }
        Click(view, 200, 20);
        Equal(selected, "3070290043", "click: list row selects map");
        Click(view, 25, 55);
        Equal(favorite, "3070290043", "click: star toggles favorite");
        Click(view, 200, 120);
        Equal(selected, "3070290044", "click: second row selects second map");
        view.SetMode(MapView.MapViewMode.Grid);
        using (var frame = PaintView(view, paint, 1000, 620)) { _ = frame; }
        Click(view, 250, 210);
        Equal(details, "3070290043", "click: grid Details button requests details");
        details = "";
        Click(view, 400, 100);
        Equal(details, "3070290044", "click: grid tile requests details");
    }

    /// <summary>Проверяет раскладку тёмной прокручиваемой панели и её бегунка.</summary>
    private static void TestScrollWidgets()
    {
        using var form = new Form { Size = new Size(420, 260) };
        var flow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Bg,
            Padding = new Padding(0),
        };
        for (int index = 0; index < 20; index++)
        {
            flow.Controls.Add(new Panel { Width = 200, Height = 30, Margin = new Padding(0, 0, 0, 4) });
        }
        var host = new DarkScrollPanel(flow) { Location = new Point(10, 10), Size = new Size(380, 200), BackColor = Theme.Bg };
        form.Controls.Add(host);
        _ = form.Handle;
        _ = host.Handle;
        host.RefreshLayout();
        Equal(flow.Width, host.ViewportWidth, "scroll panel: content width equals viewport width");
        Check(flow.Height >= 20 * 34, "scroll panel: content height sums children (" + flow.Height + ")");
        var bar = host.Controls.OfType<DarkScrollBar>().First();
        Check(bar.Parent == host && bar.MaxValue > 0, "scroll panel: dark bar shown when content overflows");
        host.ScrollToEnd();
        Check(flow.Top == -bar.MaxValue, "scroll panel: scroll to end moves content");
        host.ScrollToTop();
        Equal(flow.Top, 0, "scroll panel: scroll to top");

        using var reader = new DarkReader(string.Concat(Enumerable.Repeat("line\n", 200)), new Font("Consolas", 9.5f, FontStyle.Regular, GraphicsUnit.Point))
        {
            Location = new Point(10, 10),
            Size = new Size(360, 160),
        };
        form.Controls.Add(reader);
        _ = reader.Handle;
        reader.ScrollToTop();
        reader.ScrollToEnd();
        reader.AppendLine("last line");
        Check(true, "dark reader: scroll and append do not throw");

        // Регрессия v1.1.9: закрытый выпадающий список не должен забирать Escape
        // себе, иначе окно настроек с фокусом на списке языка не закрывается по Esc.
        using var combo = new DarkComboBox();
        var isInputKey = typeof(DarkComboBox).GetMethod("IsInputKey",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Check(isInputKey is not null &&
              !(bool)isInputKey.Invoke(combo, new object[] { Keys.Escape })!,
            "combo: Escape is passed to the form when the dropdown is closed");

        using var list = new DarkListBox { Size = new Size(220, 80) };
        list.SetItems(Enumerable.Range(0, 50).Select(index => "row " + index), -1);
        list.ScrollByWheel(-120);
        Check(list.ScrollOffset > 0, "dark list: wheel scroll moves down");
        list.ScrollByWheel(120);
        Check(list.ScrollOffset == 0, "dark list: wheel scroll moves back up");
    }

    private static HashSet<int> SampleColors(Bitmap bitmap)
    {
        var colors = new HashSet<int>();
        for (int y = 0; y < bitmap.Height; y += 2)
        {
            for (int x = 0; x < bitmap.Width; x += 2)
            {
                colors.Add(bitmap.GetPixel(x, y).ToArgb());
            }
        }
        return colors;
    }

    private static void TrySave(Bitmap bitmap, string name)
    {
        try
        {
            string folder = Path.Combine(_scratch, "render");
            Directory.CreateDirectory(folder);
            bitmap.Save(Path.Combine(folder, name));
        }
        catch
        {
            // Сохранение эталонного кадра не обязательно для прохождения проверки.
        }
    }
}
