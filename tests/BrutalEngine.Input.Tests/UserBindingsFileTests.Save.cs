using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;
using Xunit;
using static BrutalEngine.Input.Tests.ApplyUserBindingsTests;

namespace BrutalEngine.Input.Tests;

// Saving, exceptions and misuse.
public sealed partial class UserBindingsFileTests
{
    [Theory]
    [InlineData(ErrorKind.NotFound)]
    [MemberData(nameof(OtherErrors))]
    public void FailedSave_KeepsTheFile(ErrorKind kind)
    {
        byte[] old = WriteGood();
        ButtonRig rig = Changed();
        _disk.Error = new(kind, "no luck", 5);

        Assert.True(UserBindingsFile.Save(rig.Service, _files, _path).TryGetError(out EngineError error));

        Assert.Equal(_disk.Error, error);
        _disk.Error = null;
        Assert.Equal(old, _files.ReadAllBytes(_path).Value);
        AssertUnchanged(rig);
        Assert.Empty(_sink.Entries);
    }

    [Fact]
    public void Save_WhereNothingIsMounted_Fails()
    {
        EngineError error = UserBindingsFile.Save(Changed().Service, _files, VfsPath.Parse("save://map.json")).Error;

        Assert.Equal(ErrorKind.NotFound, error.Kind);
        Assert.Empty(_sink.Entries);
    }

    // FromJson would refuse the file. The entries are in a file it takes, or in one and a change that the player made.
    [Theory]
    [InlineData(4096, 1, "", null)]
    [InlineData(4096, 1, "set jump 0 key:W", "4097 overrides, expected at most 4096")]
    [InlineData(4096, 210, "", "1089591 bytes of JSON, expected at most 1048576")]
    public void Save_NeverWritesAFileThatCantBeReadBack(int count, int controlLength, string calls, string? problem)
    {
        byte[] json = Encoding.UTF8.GetBytes(
            $$"""{"version":1,"map":"map","overrides":[{{string.Join(",", Enumerable.Range(1000, count).Select(i => $$"""{"action":"a{{i}}","binding":0,"control":"{{new string('?', controlLength)}}"}"""))}}]}""");
        Assert.True(controlLength == 1 || json.Length == 1_040_423, $"{json.Length} bytes");
        Assert.True(_files.WriteAllBytes(_path, json).IsSuccess);
        ButtonRig rig = new(_map, sink: _sink);
        Assert.Equal(count, UserBindingsFile.Load(rig.Service, _files, _path).Value.Ignored.Count);
        Array.ForEach(calls.Split('|', StringSplitOptions.RemoveEmptyEntries), rig.Call);
        int writes = _disk.Writes;

        bool failed = UserBindingsFile.Save(rig.Service, _files, _path).TryGetError(out EngineError error);

        Assert.Equal(problem is not null, failed);
        if (failed)
        {
            Assert.Equal((ErrorKind.InvalidData, $"user bindings of input map 'map': {problem}"), (error.Kind, error.Message));
            Assert.Equal(writes, _disk.Writes);
            Assert.Equal(json, _files.ReadAllBytes(_path).Value);
        }
        else
        {
            Assert.Equal(count, UserBindingsFile.Load(new ButtonRig(_map).Service, _files, _path).Value.Ignored.Count);
        }
    }

    // One entry whose control has the text that makes the file as large as the limit, and one byte more. The é has two bytes.
    [Theory]
    [InlineData(1_048_576, true)]
    [InlineData(1_048_577, false)]
    public void Save_TakesAFileOfTheLimit(int size, bool isSaved)
    {
        static UserBindings Of(int length) => new("map", [new(new("jump", 0, CompositePart.None, default), "é" + new string('?', length))]);
        UserBindings bindings = Of(size - Of(0).ToJson().Length);
        Assert.Equal(size, bindings.ToJson().Length);
        ButtonRig rig = new(_map);
        _ = rig.Service.ApplyUserBindings(bindings);

        Assert.Equal(isSaved, UserBindingsFile.Save(rig.Service, _files, _path).IsSuccess);
        Assert.Equal(isSaved, _files.Exists(_path).Value);
    }

    // The file system's own go through and aren't logged. A logger lets only an OutOfMemoryException through.
    [Theory]
    [InlineData("read")]
    [InlineData("log a failure")]
    [InlineData("log entries")]
    [InlineData("save")]
    public void Exception_ChangesNothing(string from)
    {
        Exception failure = from.StartsWith("log", StringComparison.Ordinal) ? new InsufficientMemoryException() : new IOException("gone");
        RecordingSink sink = new() { Failure = failure };
        ButtonRig rig = new(_map, sink: sink);
        _ = rig.Service.ApplyUserBindings(Bindings(Before));
        rig.Call("listen run");
        InputMapDefinition bindings = rig.Service.Bindings;
        string json = from == "log a failure" ? "" : Good.Replace("]", """, {"action": "x", "binding": 0, "control": null}]""", StringComparison.Ordinal);
        Assert.True(_files.WriteAllBytes(_path, Encoding.UTF8.GetBytes(json)).IsSuccess);
        _disk.Exception = from is "read" or "save" ? failure : null;

        Exception? thrown = Record.Exception(() =>
            from == "save" ? UserBindingsFile.Save(rig.Service, _files, _path).IsSuccess : UserBindingsFile.Load(rig.Service, _files, _path).IsSuccess);

        Assert.Same(failure, thrown);
        Assert.Same(bindings, rig.Service.Bindings);
        AssertUnchanged(rig);
        Assert.Equal(_disk.Exception is null ? 1 : 0, sink.Entries.Count);
        _disk.Exception = null;
        Assert.Equal(json, Encoding.UTF8.GetString(_files.ReadAllBytes(_path).Value));
    }

    // From another thread the thread counts before the other arguments, and the service can't be null there either.
    [Theory]
    [InlineData("UserBindingsFile.Load")]
    [InlineData("UserBindingsFile.Save")]
    public void Misuse_Throws(string member)
    {
        InputService input = new ButtonRig(_map).Service;
        void Call(InputService input, VirtualFileSystem files, VfsPath path) =>
            _ = member == "UserBindingsFile.Load" ? UserBindingsFile.Load(input, files, path).IsSuccess : UserBindingsFile.Save(input, files, path).IsSuccess;

        Assert.Equal("input", Assert.Throws<ArgumentNullException>(() => Call(null!, null!, default)).ParamName);
        Assert.Equal("files", Assert.Throws<ArgumentNullException>(() => Call(input, null!, default)).ParamName);
        Assert.Equal("path", Assert.Throws<ArgumentException>(() => Call(input, _files, default)).ParamName);

        List<Exception?> elsewhere = [];
        Thread thread = new(() => elsewhere.AddRange(
        [
            Record.Exception(() => Call(input, _files, _path)),
            Record.Exception(() => Call(input, null!, default)),
            Record.Exception(() => UserBindingsFile.GetDefaultPath(_map)),
        ]));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.Equal([member, member], elsewhere[..2].Select(failure => Assert.IsType<WrongThreadException>(failure).ApiName));
        Assert.Null(elsewhere[2]);
        Assert.Equal(0, _disk.Writes);
    }

    private byte[] WriteGood()
    {
        byte[] good = Encoding.UTF8.GetBytes(Good);
        Assert.True(_files.WriteAllBytes(_path, good).IsSuccess);
        return good;
    }
}
