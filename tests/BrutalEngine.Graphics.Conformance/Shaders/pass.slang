// Conformance shaders for the Passes and pipelines category (docs/design/graphics.md section 15).
//
// vertMain passes a position and a colour through. Both inputs are float4, so a vertex attribute with fewer
// components gets the defaults the graphics API fills in (0, 0, 1 for the missing y, z, w): a Float32x2 position is
// (x, y, 0, 1), and a Float32 colour (r, 0, 0, 1). That lets one shader take every float vertex format.
//
// vertInts takes one attribute of each integer vertex format and turns each into one colour channel, so a readback
// shows what every attribute delivered: red = value.x of a Uint8x4 / 255, green = a Uint32 / 1000,
// blue = (y of a Uint32x2) / 1000, alpha = -(a Sint32) / 1000.
//
// fragMain writes the interpolated colour.

struct VertexOutput
{
    float4 position : SV_Position;
    float4 color : COLOR0;
};

[shader("vertex")]
VertexOutput vertMain(float4 position : POSITION, float4 color : COLOR0)
{
    VertexOutput output;
    output.position = position;
    output.color = color;
    return output;
}

[shader("vertex")]
VertexOutput vertInts(float4 position : POSITION, uint4 bytes : BYTES, uint word : WORD, uint2 words : WORDS, int signedWord : SIGNED)
{
    VertexOutput output;
    output.position = position;
    output.color = float4(bytes.x / 255.0, word / 1000.0, words.y / 1000.0, -signedWord / 1000.0);
    return output;
}

[shader("fragment")]
float4 fragMain(VertexOutput input) : SV_Target
{
    return input.color;
}
