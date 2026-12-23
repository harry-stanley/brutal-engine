using System;
using System.Collections.Generic;
using System.Text.Json;
using BrutalEngine.Assets;
using BrutalEngine.Core;

namespace BrutalEngine.Importers.Tests;

/// <summary>
/// An importer that declares whatever a test gives it, and accepts any settings as <c>{}</c> and imports nothing, unless
/// a test says otherwise. Not sealed: a test that needs two importer types derives the second.
/// </summary>
internal class TestImporter : IImporter
{
    private readonly Func<ImporterInfo> _info;

    /// <summary>Creates an importer with a valid declaration.</summary>
    public TestImporter(string id, params string[] extensions)
        : this(Declare(id, extensions))
    {
    }

    /// <summary>Creates an importer that always declares <paramref name="info"/>.</summary>
    public TestImporter(ImporterInfo info)
        : this(() => info)
    {
    }

    /// <summary>Creates an importer that calls <paramref name="info"/> on every read of <see cref="Info"/>.</summary>
    public TestImporter(Func<ImporterInfo> info) => _info = info;

    /// <summary>How often <see cref="Info"/> was read.</summary>
    public int InfoReads { get; private set; }

    /// <summary>What <see cref="NormalizeSettings"/> does.</summary>
    public Func<JsonElement, int, Result<ReadOnlyMemory<byte>>> Normalizing { get; init; } = (_, _) => new("{}"u8.ToArray());

    /// <summary>What <see cref="Import"/> does.</summary>
    public Func<ImportContext, Result> Importing { get; init; } = _ => Result.Success;

    public ImporterInfo Info
    {
        get
        {
            InfoReads++;
            return _info();
        }
    }

    /// <summary>A valid declaration that keeps the given list itself, not a copy.</summary>
    public static ImporterInfo Declare(string id, IReadOnlyList<string> extensions) => new()
    {
        Id = id,
        Version = 1,
        SettingsVersion = 1,
        Extensions = extensions,
        MainKind = AssetKind.FromCode("test"),
    };

    public Result<ReadOnlyMemory<byte>> NormalizeSettings(JsonElement settings, int settingsVersion) => Normalizing(settings, settingsVersion);

    public Result Import(ImportContext context) => Importing(context);
}
