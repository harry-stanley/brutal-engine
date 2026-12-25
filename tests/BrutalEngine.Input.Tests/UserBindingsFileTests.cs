using System;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;
using Xunit;
using static BrutalEngine.Input.Tests.ApplyUserBindingsTests;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

/// <summary>A player's bindings in a file. The map is named <c>map</c>, and what is in use before a call is "jump 0 key:W".</summary>
public sealed partial class UserBindingsFileTests
{
    private const string Before = "jump 0 key:W; crouch 0 ?pad:A";
    private const string Good = """{"version": 1, "map": "map", "overrides": [{"action": "run", "binding": 0, "control": "key:J"}]}""";

    private static readonly InputMap _map = Parse("game: jump key:Space; run key:R; move axis2d=key:W,key:S,key:A,key:D");
    private static readonly VfsPath _path = VfsPath.Parse("user://input/map.json");

    private readonly FailingFileSystem _disk = new();
    private readonly VirtualFileSystem _files = new();
    private readonly RecordingSink _sink = new();

    public UserBindingsFileTests()
    {
        _files.Mount("user", _disk);
    }

    public static TheoryData<ErrorKind> OtherErrors() => [.. Enum.GetValues<ErrorKind>().Where(kind => kind != ErrorKind.NotFound)];

    // An unbound slot, an added binding with a gap before it, a part, one that is changed and reset, and entries that don't fit.
    [Theory]
    [InlineData("", "jump", "+Space", "held +1")]
    [InlineData("set jump 0 key:E", "jump", "+Space", "idle", "+E", "held +1")]
    [InlineData("set jump 0 none", "jump", "+Space", "idle")]
    [InlineData("set jump 1 key:E|set jump 2 key:J|reset jump 1", "jump", "+E", "idle", "+J", "held +1", "-J +Space", "held +1 -")]
    [InlineData("set move 0 Left key:Left|set jump 0 key:E", "move", "+A", "0 0", "+Left", "-1 0")]
    [InlineData("set jump 0 key:E|reset", "jump", "+Space", "held +1")]
    [InlineData("reset|set jump 0 key:E", "jump", "+Space", "idle", "+E", "held +1")]
    public void SaveAndLoad_KeepsTheBindings(string calls, string action, params string[] callsAndReads)
    {
        ButtonRig first = new(_map);
        _ = first.Service.ApplyUserBindings(Bindings("crouch 1 key:C; run 0 ?pad:A"));
        Array.ForEach(calls.Split('|', StringSplitOptions.RemoveEmptyEntries), first.Call);
        Assert.True(UserBindingsFile.Save(first.Service, _files, _path).IsSuccess);
        byte[] saved = _files.ReadAllBytes(_path).Value;
        Assert.Equal(first.Service.GetUserBindings().ToJson(), saved);

        ButtonRig second = new(_map, sink: _sink);
        UserBindingsReport report = UserBindingsFile.Load(second.Service, _files, _path).Value;

        Assert.Equal(first.Service.GetUserBindings().Entries.Length, report.Applied + report.Ignored.Count);
        Assert.Equal(report.Ignored.Count > 0, _sink.Entries.Count == 1);
        second.AssertFrames(action, callsAndReads);
        Assert.True(UserBindingsFile.Save(second.Service, _files, _path).IsSuccess);
        Assert.Equal(saved, _files.ReadAllBytes(_path).Value);
    }

    // The file system creates the folder, and the default path is where a game looks for the file.
    [Fact]
    public void DefaultPath_IsMadeOfTheMapsName()
    {
        Assert.Equal(_path, UserBindingsFile.GetDefaultPath(_map));
        InputMap longest = Named("a.b_c-1" + new string('z', 57), "game: jump key:Space");
        Assert.Equal($"user://input/{longest.Name}.json", UserBindingsFile.GetDefaultPath(longest).ToString());

        // A map can have the name of a Windows device, and a file can't, whatever follows behind a dot.
        Assert.All(["con", "nul.a"], name =>
        {
            ArgumentException e = Assert.Throws<ArgumentException>(() => UserBindingsFile.GetDefaultPath(Named(name, "game: jump key:Space")));
            Assert.Equal("map", e.ParamName);
            Assert.Contains($"Input map '{name}'", e.Message, StringComparison.Ordinal);
        });
        Assert.Equal("map", Assert.Throws<ArgumentNullException>(() => UserBindingsFile.GetDefaultPath(null!)).ParamName);
    }

    // A file that isn't there is the normal case at the first start.
    [Theory]
    [InlineData("user://input/map.json")]
    [InlineData("save://input/map.json")]
    public void MissingFile_IsASuccessThatChangesNothing(string path)
    {
        ButtonRig rig = Changed();

        UserBindingsReport report = UserBindingsFile.Load(rig.Service, _files, VfsPath.Parse(path)).Value;

        Assert.Equal((0, 0), (report.Applied, report.Ignored.Count));
        AssertUnchanged(rig);
        Assert.Empty(_sink.Entries);
    }

    [Theory]
    [InlineData("", ErrorKind.InvalidData, "user bindings JSON: ")]
    [InlineData("""{"version": 1, "map": "map", "overrides": [{"action": "run", "binding": 0, "control": "key:J"}""", ErrorKind.InvalidData, "user bindings JSON: ")]
    [InlineData("""{"version": 1, "map": "map", "overrides": [{"action": "run", "binding": 0, "control": "key:J"}, {"action": "run"}]}""", ErrorKind.InvalidData, "user bindings JSON: overrides[1].binding")]
    [InlineData("""{"version": 2, "map": "map", "overrides": []}""", ErrorKind.Unsupported, "user bindings JSON: version 2")]
    [InlineData("""{"version": 1, "map": "maps", "overrides": []}""", ErrorKind.InvalidData, "user bindings of input map 'maps', expected 'map'")]
    public void BadFile_ChangesNothing(string json, ErrorKind kind, string message)
    {
        Assert.True(_files.WriteAllBytes(_path, Encoding.UTF8.GetBytes(json)).IsSuccess);
        ButtonRig rig = Changed();

        EngineError error = UserBindingsFile.Load(rig.Service, _files, _path).Error;

        Assert.Equal(kind, error.Kind);
        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
        AssertUnchanged(rig);
        Assert.Equal([$"Warning Input: Can't load the user bindings '{_path}': {error.Message}"], _sink.Entries);
    }

    [Theory]
    [MemberData(nameof(OtherErrors))]
    public void FailedRead_ChangesNothing(ErrorKind kind)
    {
        _disk.Error = new(kind, "no\nluck" + new string('x', 1017) + "end", 5);
        ButtonRig rig = Changed();

        EngineError error = UserBindingsFile.Load(rig.Service, _files, _path).Error;

        Assert.Equal(_disk.Error, error);
        AssertUnchanged(rig);
        Assert.Equal([$@"Warning Input: Can't load the user bindings '{_path}': no\u000Aluck{new string('x', 1017)}..."], _sink.Entries);
    }

    [Theory]
    [InlineData(1, "")]
    [InlineData(8, "")]
    [InlineData(9, " and 1 more")]
    [InlineData(4096, " and 4088 more")]
    public void Warning_IsCut(int count, string more)
    {
        // The longest texts that a path and an entry can have in the log. The entries behind the first 8 are short, or no file
        // could have as many.
        string name = new('\u0085', 127);
        var path = VfsPath.Parse($"user://{name}/{name}/{name}/map.json");
        string[] actions = [.. Enumerable.Range(0, 8).Select(i => new string('a', 63) + i)];
        ButtonRig rig = new(Map([.. actions.Select(action => Axis(action, "axis1d=key:Q,key:E"))]), sink: _sink);
        UserBindings bindings = new("map", [.. Enumerable.Range(0, count).Select(i => i < 8
            ? new UserBindingsEntry(new(actions[i], 0, CompositePart.Negative, default), new('\u0001', 100))
            : new UserBindingsEntry(new("jump", i, CompositePart.None, default), null))]);
        Assert.True(_files.WriteAllBytes(path, bindings.ToJson()).IsSuccess);

        UserBindingsReport report = UserBindingsFile.Load(rig.Service, _files, path).Value;

        Assert.Equal((0, count), (report.Applied, report.Ignored.Count));
        string line = Assert.Single(_sink.Entries);
        string listed = string.Join("; ", report.Ignored.Take(8));
        Assert.StartsWith($@"Warning Input: Ignored {count} of the user bindings '{path.ToString()[..7]}\u0085", line, StringComparison.Ordinal);
        Assert.EndsWith($"...': {listed}{more}.", line, StringComparison.Ordinal);
        Assert.InRange(line.Length - "Warning Input: ".Length, 1, 4096);
    }

    private static void AssertUnchanged(ButtonRig rig)
    {
        Assert.Equal(Before, Text(rig.Service.GetUserBindings()));
        Assert.Equal(RebindState.Listening, rig.Rebind!.State);
    }

    // A service with a change, an entry that didn't fit and a rebind that listens.
    private ButtonRig Changed()
    {
        ButtonRig rig = new(_map, sink: _sink);
        _ = rig.Service.ApplyUserBindings(Bindings(Before));
        rig.Call("listen run");
        return rig;
    }
}
