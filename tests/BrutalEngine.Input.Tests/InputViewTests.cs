using System;
using System.Linq;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed class InputViewTests
{
    // Written from docs/design/input.md section 1: public enum InputViewKind : byte { Frame = 0, FixedStep }
    [Fact]
    public void Kind_MatchesTable()
    {
        InputService service = new ButtonRig(Map(("fire", ["key:Space"]))).Service;

        Assert.Equal(
            [("Frame", (byte)0), ("FixedStep", (byte)1)],
            Enum.GetValues<InputViewKind>().Select(kind => (kind.ToString(), (byte)kind)));
        Assert.Equal((InputViewKind.Frame, InputViewKind.FixedStep), (service.Frame.Kind, service.Fixed.Kind));
    }
}
