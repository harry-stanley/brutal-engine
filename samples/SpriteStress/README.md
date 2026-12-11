# SpriteStress

A benchmark scene on the engine's Runtime host (`BrutalEngine.Runtime`): many sprites, each an entity in the run's world,
moving and bouncing inside the view. It is the M1 stress test for the world, its generated systems and the frame loop
([roadmap, M1](../../docs/09-roadmap.md)): the budget is 100,000 moving sprites at 60 FPS. It references only the engine,
no BRUTAL package directly, and runs with the JIT and as NativeAOT.

The sprites aren't drawn yet: the instanced sprite path comes in a later change, and so does the benchmark mode with its
report. Until then a windowed run shows the host's splash, then frames the scene doesn't draw into.

The code is a handful of small types:

- `Program`: takes the sample's own options out of the command line (`SampleOptions`), hands the rest to the host through
  `EngineOptions.CommandLine`, and runs `GameHost.Execute` with the game it builds.
- `SpriteStressGame`: on initialisation, spawns the scene and adds `MoveSprites` to the world's `FixedUpdate` schedule.
- `SceneSpawner`: one entity per sprite, with a `LocalTransform2D` (a position inside the view, no rotation, unit
  scale), the matching `WorldTransform2D`, a `Velocity2D` (a random direction at 40 to 160 units per second) and a
  `SpriteTint` (an opaque colour).
- `MoveSprites`: moves each sprite by its velocity times the fixed step, and on each axis mirrors a sprite that crossed an
  edge back inside (clamped into the view) and turns its velocity inwards. The world's own `TransformSystem` then writes
  every `WorldTransform2D` in `PostUpdate`.
- `SceneBounds`: the view, from (0, 0) to the main window's content size as the run's options give it (`--size`,
  default 1280x720), in content units. Runs without a window use the same size, and the bounds don't follow a later
  resize.

`Velocity2D` and `SpriteTint` are `[Component]` structs and `MoveSprites` is an `[EcsSystem]` class: their `IComponent`
and `ISystem` implementations, the query and the loop over it included, come from the World package's source generator
at build time. Nothing in the sample uses reflection.

## Running

```sh
dotnet run --project samples/SpriteStress -c Release -- [options]

# NativeAOT
dotnet publish samples/SpriteStress -c Release -r linux-x64 -o out/sprite-stress
out/sprite-stress/SpriteStress --no-graphics --frames 300
```

Every engine option works (`--headless`, `--no-graphics`, `--frames <n>`, `--size <w>x<h>`, `--gpu <selection>`,
`--validation` and the rest; the host prints them with any bad option). The sample adds two, each at most once:

| Option | Meaning |
|--------|---------|
| `--sprites <n>` | The number of sprites, 1 to 250,000. Default 100,000. |
| `--seed <n>` | The scene's seed, 0 to 2,147,483,647. Default 1. |

Values are digits only: no sign, spaces or separators. A bad or repeated sample option prints the problem and the
sample's usage and exits with code 64; every other exit code is the host's.

## Determinism

The scene is a function of the seed, the sprite count, the view's size and the number of fixed steps run. The spawner
uses its own generator (SplitMix64) and no platform maths functions, so a seed gives the same scene on every runtime.
Two runs that make the same fixed steps end with byte-identical component data: the tests check that for two 300-frame
runs without graphics on the headless host, whose clock gives every run the same steps. A run on the real clock makes as
many fixed steps as the time it took allows, so two such runs can end in different places.

## Allocation

The scene allocates no managed memory in its steady frames: the host's exit line (`0 managed bytes allocated over N
steady-state frames`) reports it, and the tests check it for 1,000 frames of 10,000 sprites on the headless host, with and
without a graphics device.

One exception is known: as a NativeAOT executable without graphics (`--no-graphics`), the line reads 32 bytes. Under
NativeAOT the first call of a generated system's `ISystem.Run` allocates 32 bytes, once per system type and process, and without graphics
the first fixed step, and so the first `MoveSprites` run, falls in a steady frame.
