using System.Runtime.CompilerServices;

// Every FreeType import takes and returns blittable types only (pointers, int, uint, CLong, CULong), so the runtime
// marshals nothing and NativeAOT needs no trimming roots (docs/design/text.md section 2, "NativeAOT and trimming").
[assembly: DisableRuntimeMarshalling]
