# SpriteStress

A benchmark scene on the engine's Runtime host (`BrutalEngine.Runtime`): many sprites, each an entity in the run's world,
moving and bouncing inside the view. It is the M1 stress test for the world, its generated systems and the frame loop
([roadmap, M1](../../docs/09-roadmap.md)): the budget is 100,000 moving sprites at 60 FPS. It references only the engine,
no BRUTAL package directly, and runs with the JIT and as NativeAOT.

A windowed run shows the host's splash, then the scene, every sprite in one instanced draw ([Rendering](#rendering)).
`--benchmark` measures a run and reports its frame times ([Benchmark](#benchmark)).

The code is a handful of small types:

- `Program`: takes the sample's own options out of the command line (`SampleOptions`), hands the rest to the host through
  `EngineOptions.CommandLine`, and runs `GameHost.Execute` with the game it builds.
- `SpriteStressGame`: adds the `SpriteRenderer` module, sized for the sprite count; on initialisation, spawns the scene
  and adds `MoveSprites` to the world's `FixedUpdate` schedule.
- `SceneSpawner`: one entity per sprite, with a `LocalTransform2D` (a position inside the view, no rotation, unit
  scale), the matching `WorldTransform2D`, a `Velocity2D` (a random direction at 40 to 160 units per second) and a
  `SpriteTint` (an opaque colour).
- `MoveSprites`: moves each sprite by its velocity times the fixed step, and on each axis mirrors a sprite that crossed an
  edge back inside (clamped into the view) and turns its velocity inwards. The world's own `TransformSystem` then writes
  every `WorldTransform2D` in `PostUpdate`.
- `Rendering/`: the sprite renderer. `SpriteRenderer` is a frame module that draws the scene; `SpriteInstance` is one
  sprite as the shader reads it; `SpriteShaders` loads the cooked shader embedded in the assembly.
- `Benchmark/`: the benchmark mode. `BenchmarkModule` records a `FrameSample` per measured frame into a
  `FrameSampleRing`; after the run `BenchmarkReport` summarises them (`Percentiles`, `ColumnStats`), prints and writes the
  report and picks the exit code. `BenchmarkGame` adds the module to the game's run.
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
`--validation` and the rest; the host prints them with any bad option). The sample adds its own, each at most once:

| Option | Meaning |
|--------|---------|
| `--sprites <n>` | The number of sprites, 1 to 250,000. Default 100,000. |
| `--seed <n>` | The scene's seed, 0 to 2,147,483,647. Default 1. |
| `--present-mode <m>` | How the swapchain presents: `fifo` (vertical sync), `mailbox` or `immediate`. Default `fifo`. A mode the GPU doesn't support falls back to `fifo`. |
| `--benchmark` | Measure the run and report it ([Benchmark](#benchmark)). |
| `--warmup <n>` | With `--benchmark`: the frames before the measured ones, 0 to 100,000. Default 120. |
| `--frames <n>` | With `--benchmark`: the measured frames, 1 to 100,000. Default 1,000. Without `--benchmark` it is the engine's option: the number of frames after which the run exits. |
| `--report <path>` | With `--benchmark`: also write the report as JSON to this fully qualified path. |

Values are digits only: no sign, spaces or separators; mode names are lower case. `--warmup` or `--report` without
`--benchmark` is an error. A bad or repeated sample option prints the problem and the sample's usage and exits with code
64; every other exit code is the host's, or with `--benchmark` the benchmark's.

## Benchmark

```sh
dotnet run --project samples/SpriteStress -c Release -- --benchmark --present-mode immediate --report /tmp/spritestress.json
```

`--benchmark` lets the run's first `--warmup` frames go by, measures the next `--frames` frames and then ends the run. With
a graphics device it runs as many frames again as the device keeps in flight (2 by default), so the last measured frames'
GPU times can arrive. Frames are counted from the game's first frame after the splash; the minimised wait isn't a frame.

Each measured frame gets these times, in milliseconds:

- `sim_ms`: the time the frame's schedules took, from their system timings. `FixedUpdate`'s timings hold only its last
  run, so they count once per fixed step the frame ran: an estimate when a frame runs more than one step. When frames
  come faster than the fixed-step rate (60 per second), most frames run no fixed step, so the median can leave out
  `FixedUpdate`'s work, `MoveSprites` included, altogether.
- `render_ms`: the CPU time from the frame modules' `Extract` to their `EndFrame`. It leaves out the device's wait for a
  free frame slot, and includes acquiring the swapchain image, so the present mode shows in it (`fifo` blocks there until
  the next vertical blank). Without a graphics device it is unavailable.
- `cpu_ms`: `sim_ms` plus `render_ms`, when the frame has a render time.
- `gpu_ms`: the GPU time of the frame's labelled passes, with timestamp queries. The benchmark reads it without waiting,
  at the start of each later frame, until the device reuses the frame's slot. A frame whose GPU work hadn't finished by
  then, or that has no labelled pass, has none. Only a frame's first 64 labelled passes are summed. The scene's one
  labelled pass is `SpriteStress.Sprites` ([Rendering](#rendering)), so this is its GPU time. `--benchmark` asks the
  host for timestamp queries as an optional graphics feature (a plain run doesn't); on a GPU whose graphics queue has no
  timestamps, the device doesn't enable them and the column is unavailable.

The report has the median and the 99th percentile of each, by the nearest-rank rule: of `n` values in ascending order, the
`p`-th percentile is the one at rank `ceil(p * n / 100)`, so the median of an even count is the lower middle value. A
column no frame has a value for is unavailable, never zero. The report also has the host's steady-state allocation
measurement for the whole run (the bytes and the steady frames it covers, as in the exit line).

It prints one line:

```text
spritestress: sprites=100000 frames=1000 present=fifo cpu_ms median=1.234 p99=2.345 sim_ms median=1.000 p99=1.500 render_ms median=0.234 p99=0.845 gpu_ms median=0.456 p99=0.567 steady_alloc_bytes=0
```

and with `--report` writes one JSON object with these members, in this order:

| Member | Value |
|--------|-------|
| `version` | 1 |
| `sprites`, `warmup`, `frames` | The run's options. |
| `present_mode` | The present mode the swapchain uses (`fifo`, `fifo-relaxed`, `mailbox` or `immediate`), or `none` without graphics. |
| `cpu_ms`, `sim_ms`, `render_ms`, `gpu_ms` | Each `{"median": ..., "p99": ...}`: numbers in milliseconds, or both `null` when the column is unavailable. |
| `gpu_frames` | The measured frames that got a GPU time. |
| `steady_alloc_bytes`, `steady_frames` | The host's steady-state allocation measurement. |

The exit code is 0 when the run completed and its steady frames allocated nothing. A run the host ended with another code
keeps that code, with no report; so does a run that ended with graphics validation messages (2). A run that ended
before its last measured frame (the window closed), a report file that can't be written, and steady frames that allocated
exit with 4; the last prints and writes the report first, and its error line names the bytes.

## Results

The M1 gate ([#388](https://github.com/harry-stanley/brutal-engine/issues/388)) on the reference machine (RTX 2070
SUPER): a NativeAOT Release build of commit `dc3abcb`, windowed at the default 1280x720, validation off, run with
`--benchmark --sprites 100000 --warmup 120 --frames 1000 --present-mode immediate`. The targets: `cpu_ms` at most
8.3 ms, at the median and the p99, and 0 managed bytes in steady frames. Times are in milliseconds, median / p99,
rounded from the reports in [results/m1](results/m1/); the machine, driver, display mode and the commands (report directory elided) are in
[results/m1/linux-x64.md](results/m1/linux-x64.md).

| OS | `cpu_ms` | `sim_ms` | `render_ms` | `gpu_ms` | `steady_alloc_bytes` | 8.3 ms CPU | 0 bytes |
|----|----------|----------|-------------|----------|----------------------|------------|---------|
| Linux (CachyOS, NVIDIA 620.85.02) | 0.818 / 3.023 | 0.006 / 2.191 | 0.812 / 0.867 | 0.227 / 0.272 | 0 over 33,905 steady frames | PASS | PASS |
| Windows 11 | not run (deviation for 0.2, [#656](https://github.com/harry-stanley/brutal-engine/issues/656)) | | | | | | |

All 1,000 measured frames have a GPU time. With validation on (`--validation`, 300 measured frames, the same options
otherwise) the Linux run exited with 0 and reported no validation message: `cpu_ms` 0.925 / 3.078, `gpu_ms` 0.244 /
0.283, 0 bytes over 11,960 steady frames ([report](results/m1/report-linux-x64-validation.json)).

`sim_ms`'s median and p99 are far apart because of the fixed step ([Benchmark](#benchmark)): it counts `FixedUpdate`,
where `MoveSprites` runs, only in frames that ran a fixed step (60 per second by default), and under `immediate` most
frames run none. By the log's timestamps the scene's 1,122 frames took under 1.4 s, so at most 84 of them ran a step.
Half of the measured frames took at least the 0.818 ms `cpu_ms` median, so the 1,000 lasted at least 0.4 s, about 24
fixed steps' worth: more than the 10 frames above the p99's rank (990). The median, 0.006 ms, is a frame that ran no
step, and the p99, 2.191 ms, is consistent with frames that ran one.

Not verified: Windows 11 (above); the min-spec budget of the [roadmap](../../docs/09-roadmap.md) (60 FPS on a min-spec
machine, which the project doesn't have); any GPU other than the RTX 2070 SUPER, other drivers and other present modes;
macOS (best-effort, [ADR-0015](../../docs/adr/0015-tested-platforms-windows-linux.md)).

## Rendering

`SpriteRenderer` is the simple instanced path the M1 roadmap names; batching, sorting, atlases and materials are M2's.
Each frame:

- `Extract`, the only phase that reads the world, copies every entity's `WorldTransform2D` and `SpriteTint` into the
  renderer's staging memory as 32-byte `SpriteInstance`s: the world matrix's three rows, the packed tint and 4 reserved
  bytes. The staging memory comes from the engine allocator (`EngineOptions.Allocator`, or a heap allocator) and is sized
  at start-up for `--sprites`; a world with more sprites throws.
- `Record` allocates `32 * n` bytes of per-frame transient vertex memory, copies the instances in, and records one render
  pass over the swapchain image, labelled `SpriteStress.Sprites`, that clears it to a dark blue and makes one draw of 6
  vertices and `n` instances. 250,000 sprites (the `--sprites` maximum) need 8,000,000 bytes, inside the device's default
  8 MiB upload ring per frame. A frame without a swapchain image (minimised, skipped) records nothing; a failed transient
  allocation leaves the pass with no draw and logs a warning.

The shader, `Shaders/sprite.slang`, makes each sprite's quad from the vertex index: 8 view units square at unit scale,
centred on the sprite's origin, placed by its world matrix and projected from the view (the window's content size, the
scene's bounds) onto the swapchain image. It colours the quad with the tint times a small white disc texture made at
start-up and uploaded once, alpha-blended over what's below. On an sRGB swapchain the tint is decoded to linear first.
The renderer makes one pipeline per swapchain format at start-up. It owns GPU objects of the device, so when the device
is lost and the host recovers it, the renderer makes every object again (the texture, uploaded again, the sampler, the
pipelines and the bind group among them) and the next frame draws again. After changing the shader, cook it again and
commit the SPIR-V with it:

```sh
dotnet run --project tools/BrutalEngine.Cook -c Release -- shader --manifest samples/SpriteStress/Shaders/shaders.cook.json
```

CI's `cook` job cooks the manifest again and fails on any difference.

## Determinism

The scene is a function of the seed, the sprite count, the view's size and the number of fixed steps run. The spawner
uses its own generator (SplitMix64) and no platform maths functions, so a seed gives the same scene on every runtime.
Two runs that make the same fixed steps end with byte-identical component data: the tests check that for two 300-frame
runs without graphics on the headless host, whose clock gives every run the same steps. A run on the real clock makes as
many fixed steps as the time it took allows, so two such runs can end in different places.

## Allocation

The scene allocates no managed memory in its steady frames: the host's exit line (`0 managed bytes allocated over N
steady-state frames`) reports it, and the tests check it for 1,000 frames of 10,000 sprites on the headless host, with and
without a graphics device. The first draw in each frame slot makes that slot's transient memory ring, which allocates,
so the renderer marks those frames as not steady. That holds for the NativeAOT executable too, with and without
graphics. Without graphics the
first fixed step, and so the first `MoveSprites` run, falls in a steady frame, and a system's first run allocates
nothing ([world design](../../docs/design/world.md#7-schedules), "Running a system").
