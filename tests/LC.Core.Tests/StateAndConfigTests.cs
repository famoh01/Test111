using System.Text.Json;
using LC.Core.Models;
using LC.Core.State;
using LC.Core.Util;
using Xunit;

namespace LC.Core.Tests;

public class StateAndConfigTests
{
    [Fact]
    public void ClientState_RoundTrips()
    {
        using var ws = new TestWorkspace();
        var path = ws.Path_("state.json");
        var state = new ClientState
        {
            InstalledVersion = "2018.11.03.0001",
            InstalledSequence = 3,
            RootHash = HashUtil.Sha256Hex("root"),
            Initialized = true,
            TotalPlays = 5
        };
        state.Save(path);

        var loaded = ClientState.Load(path);
        Assert.Equal(state.InstalledVersion, loaded.InstalledVersion);
        Assert.Equal(3, loaded.InstalledSequence);
        Assert.True(loaded.Initialized);
        Assert.Equal(5, loaded.TotalPlays);
    }

    [Fact]
    public void ClientState_LoadMissingFile_ReturnsDefault()
    {
        using var ws = new TestWorkspace();
        var loaded = ClientState.Load(ws.Path_("nope.json"));
        Assert.False(loaded.Initialized);
        Assert.Equal("0.0.0", loaded.InstalledVersion);
    }

    [Fact]
    public void ClientState_LoadCorruptFile_ReturnsDefault()
    {
        using var ws = new TestWorkspace();
        var path = ws.WriteFile("bad.json", "{ this is not json");
        var loaded = ClientState.Load(path);
        Assert.False(loaded.Initialized);
    }

    [Fact]
    public void LauncherConfig_MissingFile_UsesDefaultsAndResolvesGameDir()
    {
        var config = LauncherConfig.Load(Path.Combine(Path.GetTempPath(), "no-such-config.json"));
        Assert.Equal("LAST CHAOS", config.Title);
        Assert.True(Path.IsPathRooted(config.GameDirectory));
        Assert.EndsWith("game", config.GameDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(4, config.Network.ParallelDownloads);
    }

    [Fact]
    public void LauncherConfig_LoadsOverridesAndResolvesRelativePaths()
    {
        using var ws = new TestWorkspace();
        var configPath = ws.WriteFile("launcher.config.json", """
        {
          "title": "Custom Realm",
          "updateBaseUrl": "https://patches.example.com/lc/",
          "gameDirectory": "client files",
          "network": { "parallelDownloads": 8, "requestTimeoutSeconds": 90 },
          "update": { "autoUpdate": false }
        }
        """);

        var config = LauncherConfig.Load(configPath);
        Assert.Equal("Custom Realm", config.Title);
        Assert.Equal(Path.Combine(ws.Root, "client files"), config.GameDirectory);
        Assert.Equal(8, config.Network.ParallelDownloads);
        Assert.Equal(90, config.Network.RequestTimeoutSeconds);
        Assert.False(config.Update.AutoUpdate);
        Assert.Equal("https://patches.example.com/lc/release.json", config.ResolveUpdateUrl("release.json"));
    }

    [Fact]
    public void LauncherConfig_ClampsOutOfRangeNetworkValues()
    {
        using var ws = new TestWorkspace();
        var configPath = ws.WriteFile("launcher.config.json", """
        { "network": { "parallelDownloads": 999, "requestTimeoutSeconds": 1, "maxRetries": -5 } }
        """);
        var config = LauncherConfig.Load(configPath);
        Assert.Equal(16, config.Network.ParallelDownloads);
        Assert.Equal(5, config.Network.RequestTimeoutSeconds);
        Assert.Equal(0, config.Network.MaxRetries);
    }

    [Fact]
    public void LauncherConfig_CorruptFile_FallsBackToDefaults()
    {
        using var ws = new TestWorkspace();
        var configPath = ws.WriteFile("launcher.config.json", "{ not json ");
        var config = LauncherConfig.Load(configPath);
        Assert.Equal("http://localhost:8080/", config.UpdateBaseUrl);
    }

    [Fact]
    public void GameSettings_ClampEnforcesRanges()
    {
        var s = new GameSettings { ResolutionWidth = 99999, ResolutionHeight = 1, MasterVolume = -5, MusicVolume = 250 };
        s.Clamp();
        Assert.Equal(7680, s.ResolutionWidth);
        Assert.Equal(480, s.ResolutionHeight);
        Assert.Equal(0, s.MasterVolume);
        Assert.Equal(100, s.MusicVolume);
    }

    [Fact]
    public void GameSettings_RoundTripThroughJson()
    {
        var settings = new GameSettings { ResolutionWidth = 2560, Fullscreen = false, VideoPreset = VideoPreset.Quality };
        var json = JsonSerializer.Serialize(settings, JsonSerializerOptionsFactory.Compact);
        var back = JsonSerializer.Deserialize<GameSettings>(json, JsonSerializerOptionsFactory.Compact)!;
        Assert.Equal(2560, back.ResolutionWidth);
        Assert.False(back.Fullscreen);
        Assert.Equal(VideoPreset.Quality, back.VideoPreset);
        Assert.Contains("Quality", json, StringComparison.Ordinal);
    }

    [Fact]
    public void IniFile_UpdatePreservesExistingKeysAndComments()
    {
        using var ws = new TestWorkspace();
        var path = ws.WriteFile("option.ini", "; Last Chaos options\r\n[GRAPHIC]\r\nWidth=800\r\nHeight=600\r\nSomeUnknownKey=abc\r\n[SOUND]\r\nBgmVolume=30\r\n");

        IniFile.Update(path, "GRAPHIC", new Dictionary<string, string> { ["Width"] = "1920", ["Height"] = "1080", ["Vsync"] = "1" });

        var text = File.ReadAllText(path);
        Assert.Contains("; Last Chaos options", text);
        Assert.Contains("Width=1920", text);
        Assert.Contains("Height=1080", text);
        Assert.Contains("Vsync=1", text);
        Assert.Contains("SomeUnknownKey=abc", text);
        Assert.Contains("BgmVolume=30", text);

        var values = IniFile.Read(path);
        Assert.Equal("1920", values["GRAPHIC"]["Width"]);
        Assert.Equal("30", values["SOUND"]["BgmVolume"]);
    }

    [Fact]
    public void IniFile_UpdateCreatesMissingSection()
    {
        using var ws = new TestWorkspace();
        var path = ws.WriteFile("option.ini", "[GRAPHIC]\r\nWidth=800\r\n");
        IniFile.Update(path, "NETWORK", new Dictionary<string, string> { ["Region"] = "Iris" });
        var values = IniFile.Read(path);
        Assert.Equal("Iris", values["NETWORK"]["Region"]);
        Assert.Equal("800", values["GRAPHIC"]["Width"]);
    }

    [Fact]
    public void IniFile_HandlesUtf16AndAnsiEncoding()
    {
        using var ws = new TestWorkspace();
        var utf16 = ws.Path_("u16.ini");
        File.WriteAllText(utf16, "[S]\r\nKey=Value\r\n", System.Text.Encoding.Unicode);
        Assert.Equal("Value", IniFile.ReadValue(utf16, "S", "Key"));

        var ansi = ws.Path_("ansi.ini");
        File.WriteAllBytes(ansi, System.Text.Encoding.Latin1.GetBytes("[S]\r\nName=Æther\r\n"));
        Assert.Equal("Æther", IniFile.ReadValue(ansi, "S", "Name"));
    }

    [Fact]
    public void ReleaseInfo_VolumesFallBackToLegacySinglePack()
    {
        var legacy = new ReleaseInfo { PackFile = "patch.zip", PackSize = 100, PackSha256 = "abc" };
        Assert.Single(legacy.Volumes);
        Assert.Equal("patch.zip", legacy.Volumes[0].Name);

        var multi = new ReleaseInfo
        {
            PackFiles = [new PackVolume { Name = "a", Size = 1 }, new PackVolume { Name = "b", Size = 2 }]
        };
        Assert.Equal(2, multi.Volumes.Count);
        Assert.Equal(3, multi.TotalPackBytes);
    }

    [Fact]
    public void Json_SerializationIsCompactAndStable()
    {
        var release = new ReleaseInfo { Sequence = 7, Version = "1.2.3", FileCount = 10 };
        var json = JsonSerializer.Serialize(release, JsonSerializerOptionsFactory.Compact);
        Assert.DoesNotContain("\n", json);
        Assert.Contains("\"sequence\":7", json);
        var back = JsonSerializer.Deserialize<ReleaseInfo>(json, JsonSerializerOptionsFactory.Compact)!;
        Assert.Equal(7, back.Sequence);
        Assert.Equal("lc-release/1", back.Format);
    }

    [Theory]
    [InlineData("1.0.1", "1.0.0", true)]
    [InlineData("1.0.0", "1.0.1", false)]
    [InlineData("2018.11.03", "2018.11.02", true)]
    [InlineData("2018.11.02", "2018.11.03", false)]
    [InlineData("v2.0", "1.9.9", true)]
    [InlineData("1.0", "1.0.0", false)]
    public void VersionUtil_ComparesNumerically(string candidate, string current, bool expected)
        => Assert.Equal(expected, VersionUtil.IsNewer(candidate, current));

    [Fact]
    public void VersionUtil_SanitizesFileNames()
    {
        Assert.Equal("1.2.3", VersionUtil.SanitizeForFileName("1.2.3"));
        Assert.DoesNotContain(' ', VersionUtil.SanitizeForFileName("build 5"));
    }
}
