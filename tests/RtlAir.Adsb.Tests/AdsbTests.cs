using RtlAir.Adsb;
using Xunit;

namespace RtlAir.Adsb.Tests;

/// <summary>
/// The test messages and expected values are taken from the examples in the openly available textbook "The 1090 Megahertz Riddle" (Junzi Sun).
/// テスト用のメッセージと期待値は、公開されている教科書『The 1090 Megahertz Riddle』（Junzi Sun）の例から取っている。
/// </summary>
public class AdsbTests
{
    private const string IdentificationFrame = "8D4840D6202CC371C32CE0576098";
    private const string EvenPositionFrame = "8D40621D58C382D690C8AC2863A7";
    private const string OddPositionFrame = "8D40621D58C386435CC412692AD6";
    private const string VelocityFrame = "8D485020994409940838175B284F";

    private static byte[] Hex(string text) => Convert.FromHexString(text);

    private static AdsbMessage Decode(string hex)
    {
        AdsbMessage? message = AdsbDecoder.Decode(Hex(hex));
        Assert.NotNull(message);
        return message;
    }

    [Theory]
    [InlineData(IdentificationFrame)]
    [InlineData(EvenPositionFrame)]
    [InlineData(OddPositionFrame)]
    [InlineData(VelocityFrame)]
    public void KnownFramesPassCrc(string hex)
    {
        Assert.Equal(0u, ModeSCrc.Remainder(Hex(hex)));
    }

    [Fact]
    public void CrcDetectsCorruption()
    {
        byte[] frame = Hex(IdentificationFrame);
        // Two bits in error, beyond the error-correction capability
        // 2 ビットの誤りで、訂正能力を超える
        frame[5] ^= 0x41;
        Assert.NotEqual(0u, ModeSCrc.Remainder(frame));
        Assert.False(ModeSCrc.CheckAndFix(frame));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(40)]
    [InlineData(111)]
    public void CrcFixesSingleBitError(int bit)
    {
        byte[] original = Hex(IdentificationFrame);
        byte[] frame = [.. original];
        frame[bit / 8] ^= (byte)(0x80 >> (bit % 8));

        Assert.True(ModeSCrc.CheckAndFix(frame));
        Assert.Equal(original, frame);
    }

    [Fact]
    public void DecodesCallsign()
    {
        AdsbMessage message = Decode(IdentificationFrame);
        Assert.Equal("4840D6", message.IcaoHex);
        Assert.Equal(4, message.TypeCode);
        Assert.Equal("KLM1023", message.Callsign);
    }

    [Fact]
    public void DecodesAltitude()
    {
        AdsbMessage message = Decode(EvenPositionFrame);
        Assert.Equal("40621D", message.IcaoHex);
        Assert.Equal(38000, message.AltitudeFeet);
    }

    [Theory]
    [InlineData(EvenPositionFrame, false, 52.25720)]
    [InlineData(OddPositionFrame, true, 52.26578)]
    public void DecodesPositionWithNearbyReference(string hex, bool expectOdd, double expectedLatitude)
    {
        AdsbMessage message = Decode(hex);
        Assert.NotNull(message.Position);
        Assert.Equal(expectOdd, message.Position.Value.IsOdd);

        // The reference point is placed about 100 km from the true position.
        // 基準点を実際の位置から約 100 km 離れた場所に置く。
        GeoPoint decoded = Cpr.DecodeWithReference(message.Position.Value, new GeoPoint(51.5, 4.9));
        // The two messages were sent at different moments, so the aircraft position differs slightly; these two latitudes are the ones given in the textbook.
        // 2 つのメッセージは送信時刻が異なるため航空機の位置がわずかに違う。教科書に載っているのがこの 2 つの緯度である。
        Assert.Equal(expectedLatitude, decoded.Latitude, 0.0001);
        Assert.Equal(3.92, decoded.Longitude, 0.02);
    }

    [Fact]
    public void DecodesVelocity()
    {
        AdsbMessage message = Decode(VelocityFrame);
        Assert.Equal(19, message.TypeCode);
        Assert.NotNull(message.GroundSpeedKnots);
        Assert.NotNull(message.TrackDegrees);
        Assert.Equal(159.20, message.GroundSpeedKnots.Value, 0.01);
        Assert.Equal(182.88, message.TrackDegrees.Value, 0.01);
        Assert.Equal(-832, message.VerticalRateFpm);
    }

    [Fact]
    public void IgnoresNonAdsbFormats()
    {
        byte[] frame = Hex(IdentificationFrame);
        // Downlink format 11
        // ダウンリンクフォーマット 11
        frame[0] = 0x5D;
        Assert.Null(AdsbDecoder.Decode(frame));
    }

    [Theory]
    [InlineData(0, 59)]
    [InlineData(35.6, 48)]
    [InlineData(88, 1)]
    public void LongitudeZoneCountMatchesStandard(double latitude, int expected)
    {
        Assert.Equal(expected, Cpr.LongitudeZoneCount(latitude));
    }

    [Fact]
    public void TrackerCombinesMessagesPerAircraft()
    {
        var tracker = new AircraftTracker(new GeoPoint(51.5, 4.9));
        DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        tracker.Update(Decode(EvenPositionFrame), now);
        tracker.Update(Decode(OddPositionFrame), now.AddSeconds(1));
        tracker.Update(Decode(IdentificationFrame), now.AddSeconds(1));

        IReadOnlyList<Aircraft> list = tracker.Snapshot(now.AddSeconds(2));
        Assert.Equal(2, list.Count);
        Aircraft positioned = list.Single(a => a.IcaoHex == "40621D");
        Assert.Equal(2, positioned.MessageCount);
        Assert.Equal(38000, positioned.AltitudeFeet);
        Assert.NotNull(positioned.Position);
        Assert.Equal(52.26578, positioned.Position.Value.Latitude, 0.0001);
        Assert.Equal("KLM1023", list.Single(a => a.IcaoHex == "4840D6").Callsign);
    }

    [Fact]
    public void TrackerDropsStaleAircraft()
    {
        // When no new message arrives for longer than the configured time, the aircraft is removed from the list.
        // 設定した時間を超えて新しいメッセージが来なければ、航空機は一覧から外される。
        var tracker = new AircraftTracker(new GeoPoint(51.5, 4.9)) { Timeout = TimeSpan.FromSeconds(30) };
        DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        tracker.Update(Decode(EvenPositionFrame), now);

        Assert.Single(tracker.Snapshot(now.AddSeconds(10)));
        Assert.Empty(tracker.Snapshot(now.AddSeconds(31)));
    }

    [Fact]
    public void DemodulatorFindsFrameInSyntheticSignal()
    {
        byte[] expected = Hex(IdentificationFrame);
        byte[] iq = SynthesizeSignal(expected, leadingSamples: 500, trailingSamples: 500);

        var received = new List<byte[]>();
        var demodulator = new ModeSDemodulator();
        demodulator.Process(iq, frame => received.Add(frame.ToArray()));

        Assert.Single(received);
        Assert.Equal(expected, received[0]);
    }

    [Fact]
    public void DemodulatorHandlesFrameSplitAcrossBlocks()
    {
        byte[] expected = Hex(VelocityFrame);
        byte[] iq = SynthesizeSignal(expected, leadingSamples: 300, trailingSamples: 600);

        var received = new List<byte[]>();
        var demodulator = new ModeSDemodulator();
        // Cut right in the middle of the message.
        // メッセージのちょうど真ん中で切る。
        int cut = 2 * (300 + 120);
        demodulator.Process(iq.AsSpan(0, cut), frame => received.Add(frame.ToArray()));
        demodulator.Process(iq.AsSpan(cut), frame => received.Add(frame.ToArray()));

        Assert.Single(received);
        Assert.Equal(expected, received[0]);
    }

    [Fact]
    public void DemodulatorFindsNothingInNoise()
    {
        var random = new Random(3);
        var iq = new byte[2 * 200_000];
        for (int n = 0; n < iq.Length; n++)
        {
            iq[n] = (byte)(127 + random.Next(-4, 5));
        }
        int frames = 0;
        new ModeSDemodulator().Process(iq, _ => frames++);
        Assert.Equal(0, frames);
    }

    /// <summary>
    /// Generates the pulse waveform of one message at 2MSPS, padded before and after with low-level noise.
    /// 2MSPS でメッセージ 1 件分のパルス波形を生成し、前後に低レベルのノイズを詰める。
    /// </summary>
    private static byte[] SynthesizeSignal(byte[] frame, int leadingSamples, int trailingSamples)
    {
        var random = new Random(11);
        var levels = new List<bool>();
        levels.AddRange(Enumerable.Repeat(false, leadingSamples));
        // Preamble: samples 0, 2, 7 and 9 are pulses.
        // プリアンブル：サンプル 0、2、7、9 がパルス。
        for (int n = 0; n < 16; n++)
        {
            levels.Add(n is 0 or 2 or 7 or 9);
        }
        foreach (byte value in frame)
        {
            for (int bit = 7; bit >= 0; bit--)
            {
                bool one = (value >> bit & 1) == 1;
                levels.Add(one);
                levels.Add(!one);
            }
        }
        levels.AddRange(Enumerable.Repeat(false, trailingSamples));

        var iq = new byte[levels.Count * 2];
        for (int n = 0; n < levels.Count; n++)
        {
            double amplitude = levels[n] ? 60 : 0;
            iq[2 * n] = (byte)Math.Round(127.5 + amplitude + random.Next(-2, 3));
            iq[2 * n + 1] = (byte)Math.Round(127.5 + random.Next(-2, 3));
        }
        return iq;
    }
}
