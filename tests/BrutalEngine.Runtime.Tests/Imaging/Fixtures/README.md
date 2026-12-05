# PNG decoder fixtures

Small PNGs for `PngDecoderTests.FilterType_Decodes`, written by `make_fixtures.py` (`python3 -I make_fixtures.py`, needs
Pillow). The script filters each row itself from the PNG specification (section 9.2), compresses with Python's zlib and
checks every file with Pillow, so neither the decoder under test nor the test-side encoder made them. Every pixel
channel is `(x * 41 + y * 73 + c * 101 + x * y * 29 + (x ^ y) * 17) & 0xFF` for column `x`, row `y` and channel `c`.

| File | Size | Colour type | Row filters |
|------|------|-------------|-------------|
| `filter-0-rgba.png` | 7x5 | 6 (RGBA) | 0 (None) on every row |
| `filter-1-rgba.png` | 7x5 | 6 (RGBA) | 1 (Sub) on every row |
| `filter-2-rgba.png` | 7x5 | 6 (RGBA) | 2 (Up) on every row |
| `filter-3-rgba.png` | 7x5 | 6 (RGBA) | 3 (Average) on every row |
| `filter-4-rgba.png` | 7x5 | 6 (RGBA) | 4 (Paeth) on every row |
| `mixed-rgb.png` | 7x8 | 2 (RGB) | 4, 3, 2, 1, 0, 4, 3, 1 from the top |
