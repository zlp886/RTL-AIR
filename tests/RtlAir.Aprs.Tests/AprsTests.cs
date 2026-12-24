using System.Text;
using RtlAir.Aprs;

namespace RtlAir.Aprs.Tests;

public class FramingTests
{
    [Fact]
    public void FcsMatchesThePublishedCheckValue()
    {
        // The check value of CRC-16/X-25 for the text "123456789" is 0x906E.
        // CRC-16/X-25 で文字列 "123456789" を計算したときのチェック値は 0x906E。
        Assert.Equal(0x906E, (ushort)~Fcs.Register(Encoding.ASCII.GetBytes("123456789")));
    }

    [Fact]
    public void DeframerRecoversAFrameWithStuffedBits()
    {
        // 0xFF bytes in the content force zeros to be inserted.
        // 内容に 0xFF のバイトがあると、0 の挿入が必ず起きる。
        byte[] frame = [.. TestSignal.Frame("JA1ZZZ-9", "APRS", ["WIDE1-1"], ">test"), 0xFF, 0xFF, 0x7E, 0x00];
        var found = new List<byte[]>();
        var deframer = new HdlcDeframer(found.Add);
        foreach (bool bit in TestSignal.DataBits(frame))
        {
            deframer.Bit(bit);
        }
        Assert.Equal(frame, Assert.Single(found));
    }

    [Fact]
    public void DeframerRejectsACorruptedFrame()
    {
        List<bool> bits = TestSignal.DataBits(TestSignal.Frame("JA1ZZZ", "APRS", [], ">test"));
        bits[30 * 8 + 20] ^= true;
        var found = new List<byte[]>();
        var deframer = new HdlcDeframer(found.Add);
        bits.ForEach(deframer.Bit);
        Assert.Empty(found);
    }

    [Fact]
    public void FrameAddressesAreRead()
    {
        byte[] bytes = TestSignal.Frame("JA1ZZZ-9", "APRS", ["JA1YYY-3", "WIDE2-1"], "!hello", repeated: [true, false]);
        Ax25Frame? frame = Ax25Frame.Parse(bytes);
        Assert.NotNull(frame);
        Assert.Equal("JA1ZZZ-9", frame.Source.ToString());
        Assert.Equal("APRS", frame.Destination.ToString());
        Assert.Equal(["JA1YYY-3*", "WIDE2-1"], frame.PathText());
        Assert.True(frame.IsUi);
        Assert.Equal("!hello", frame.InfoText());
    }

    [Fact]
    public void GarbageIsNotAFrame()
    {
        Assert.Null(Ax25Frame.Parse(new byte[20]));
    }

    [Fact]
    public void ShiftJisCommentsAreRead()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[] bytes = [.. TestSignal.Frame("JA1ZZZ", "APRS", [], ">"), .. Encoding.GetEncoding(932).GetBytes("東京")];
        Assert.Equal(">東京", Ax25Frame.Parse(bytes)!.InfoText());
    }
}

/// <summary>
/// The example packets and expected values are taken from the APRS Protocol Reference 1.0.1.
/// パケットの例と期待値は APRS Protocol Reference 1.0.1 から取っている。
/// </summary>
public class PacketTests
{
    private static AprsPacket Parse(string line)
    {
        AprsPacket? packet = AprsPacket.ParseText(line);
        Assert.NotNull(packet);
        return packet;
    }

    [Fact]
    public void PlainPosition()
    {
        AprsPacket packet = Parse("JA1ZZZ>APRS,WIDE1-1:!4903.50N/07201.75W-Test /A=001234");
        Assert.Equal(AprsPacketType.Position, packet.Type);
        Assert.Equal(49 + 3.50 / 60, packet.Latitude!.Value, 6);
        Assert.Equal(-(72 + 1.75 / 60), packet.Longitude!.Value, 6);
        Assert.Equal('/', packet.SymbolTable);
        Assert.Equal('-', packet.SymbolCode);
        Assert.Equal(1234, packet.AltitudeFeet);
        Assert.Equal("Test", packet.Comment);
        Assert.Null(packet.CourseDegrees);
        Assert.Equal(["WIDE1-1"], packet.Path);
    }

    [Fact]
    public void PositionWithTimeCourseAndSpeed()
    {
        AprsPacket packet = Parse("JA1ZZZ-9>APRS:@092345z4903.50N/07201.75W>088/036");
        Assert.Equal(49 + 3.50 / 60, packet.Latitude!.Value, 6);
        Assert.Equal(88, packet.CourseDegrees);
        Assert.Equal(36, packet.SpeedKnots);
        Assert.Equal("", packet.Comment);
    }

    [Fact]
    public void EasternAndSouthernHemispheres()
    {
        AprsPacket packet = Parse("JA1ZZZ>APRS:=3540.50S/13945.25E-");
        Assert.Equal(-(35 + 40.50 / 60), packet.Latitude!.Value, 6);
        Assert.Equal(139 + 45.25 / 60, packet.Longitude!.Value, 6);
    }

    [Fact]
    public void CompressedPosition()
    {
        AprsPacket packet = Parse("JA1ZZZ>APRS:=/5L!!<*e7>7P[comment");
        Assert.Equal(49.5, packet.Latitude!.Value, 4);
        Assert.Equal(-72.75, packet.Longitude!.Value, 4);
        Assert.Equal('>', packet.SymbolCode);
        Assert.Equal(88, packet.CourseDegrees);
        Assert.Equal(36.2, packet.SpeedKnots!.Value, 1);
        Assert.Equal("comment", packet.Comment);
    }

    [Fact]
    public void CompressedPositionWithAltitude()
    {
        // "S]" is 10004 feet when the last character says that the two before it hold an altitude.
        // 最後の文字が「前の 2 文字は高度」であることを示すとき、"S]" は 10004 フィートになる。
        AprsPacket packet = Parse("JA1ZZZ>APRS:!/5L!!<*e7OS]S");
        Assert.InRange(packet.AltitudeFeet!.Value, 10004, 10005);
        Assert.Null(packet.CourseDegrees);
    }

    [Fact]
    public void MicE()
    {
        // Destination S32U6T: 33 degrees 25.64 minutes north, west. Content: 12 degrees 7.74 minutes, 20 knots, course 251.
        // 宛先 S32U6T：北緯 33 度 25.64 分、西経。内容：12 度 7.74 分、20 ノット、進路 251。
        AprsPacket packet = Parse("JA1ZZZ-9>S32U6T:`(_fn\"Oj/Hello");
        Assert.Equal(AprsPacketType.MicE, packet.Type);
        Assert.Equal(33 + 25.64 / 60, packet.Latitude!.Value, 6);
        Assert.Equal(-(12 + 7.74 / 60), packet.Longitude!.Value, 6);
        Assert.Equal(20, packet.SpeedKnots);
        Assert.Equal(251, packet.CourseDegrees);
        Assert.Equal('j', packet.SymbolCode);
        Assert.Equal('/', packet.SymbolTable);
        Assert.Equal("Hello", packet.Comment);
    }

    [Fact]
    public void MicEInJapan()
    {
        // 35 degrees 40.50 minutes north, 139 degrees 45.25 minutes east, standing still, 61 metres above sea level.
        // The fifth character of the destination being a letter adds 100 to the longitude.
        // 北緯 35 度 40.50 分、東経 139 度 45.25 分、停止中、海抜 61 メートル。
        // 宛先の 5 文字目が英字なので、経度に 100 が加わる。
        string longitude = new([(char)(39 + 28), (char)(45 + 28), (char)(25 + 28)]);
        string still = new([(char)28, (char)28, (char)28]);
        AprsPacket packet = Parse($"JA1ZZZ-7>354PU0:`{longitude}{still}>/\"4T}}");
        Assert.Equal(35 + 40.50 / 60, packet.Latitude!.Value, 6);
        Assert.Equal(139 + 45.25 / 60, packet.Longitude!.Value, 6);
        Assert.Equal(0, packet.SpeedKnots);
        Assert.Null(packet.CourseDegrees);
        Assert.Equal(61 * 3.28084, packet.AltitudeFeet!.Value, 1);
    }

    [Fact]
    public void ObjectTakesItsOwnName()
    {
        AprsPacket packet = Parse("JA1ZZZ>APRS:;LEADER   *092345z4903.50N/07201.75W>088/036");
        Assert.Equal(AprsPacketType.Object, packet.Type);
        Assert.Equal("LEADER", packet.Name);
        Assert.Equal("JA1ZZZ", packet.Source);
        Assert.Equal(88, packet.CourseDegrees);
        Assert.False(packet.Killed);
        Assert.True(Parse("JA1ZZZ>APRS:;LEADER   _092345z4903.50N/07201.75W>").Killed);
    }

    [Fact]
    public void Item()
    {
        AprsPacket packet = Parse("JA1ZZZ>APRS:)AID #2!4903.50N/07201.75WA");
        Assert.Equal(AprsPacketType.Item, packet.Type);
        Assert.Equal("AID #2", packet.Name);
        Assert.NotNull(packet.Latitude);
    }

    [Fact]
    public void MessageAndStatus()
    {
        AprsPacket message = Parse("JA1ZZZ>APRS::JA1YYY-7 :Hello{003");
        Assert.Equal(AprsPacketType.Message, message.Type);
        Assert.Equal("JA1YYY-7", message.Addressee);
        Assert.Equal("Hello{003", message.Comment);

        AprsPacket status = Parse("JA1ZZZ>APRS:>On the air");
        Assert.Equal(AprsPacketType.Status, status.Type);
        Assert.Equal("On the air", status.Comment);
    }

    [Fact]
    public void WeatherKeepsTheWindOutOfTheCourse()
    {
        AprsPacket packet = Parse("JA1ZZZ>APRS:!4903.50N/07201.75W_220/004g005t077");
        Assert.Equal(AprsPacketType.Weather, packet.Type);
        Assert.Null(packet.CourseDegrees);
    }

    [Fact]
    public void ThirdPartyPacketDescribesTheInnerStation()
    {
        AprsPacket packet = Parse("JA1YYY-10>APRS:}JA1ZZZ-9>APRS,TCPIP,JA1YYY-10*:!4903.50N/07201.75W-");
        Assert.Equal("JA1ZZZ-9", packet.Name);
        Assert.NotNull(packet.Latitude);
    }

    [Theory]
    [InlineData("JA1ZZZ>APRS:!4903.50X/07201.75W-")]
    [InlineData("JA1ZZZ>APRS:!4963.50N/07201.75W-")]
    [InlineData("JA1ZZZ>APRS:!4903.50N/0720")]
    [InlineData("JA1ZZZ>APRS:`short")]
    [InlineData("JA1ZZZ>APRS:")]
    public void BrokenContentGivesNoPosition(string line)
    {
        Assert.Null(Parse(line).Latitude);
    }

    [Fact]
    public void TrackerMergesPacketsAndDropsKilledObjects()
    {
        var tracker = new StationTracker();
        DateTime now = DateTime.UtcNow;
        tracker.Update(Parse("JA1ZZZ>APRS:!4903.50N/07201.75W>088/036moving"), now);
        tracker.Update(Parse("JA1ZZZ>APRS:>status text"), now);
        tracker.Update(Parse("JA1ZZZ>APRS::JA1YYY   :private"), now);
        tracker.Update(Parse("JA1ZZZ>APRS:;LEADER   *092345z4903.50N/07201.75W>"), now);

        IReadOnlyList<Station> stations = tracker.Snapshot(now);
        Assert.Equal(2, stations.Count);
        Station station = stations.Single(s => s.Name == "JA1ZZZ");
        Assert.Equal(3, station.PacketCount);
        Assert.Equal("status text", station.Comment);
        Assert.Equal(88, station.CourseDegrees);

        tracker.Update(Parse("JA1ZZZ>APRS:;LEADER   _092345z4903.50N/07201.75W>"), now);
        Assert.Single(tracker.Snapshot(now));
        Assert.Empty(tracker.Snapshot(now + TimeSpan.FromHours(2)));
    }
}

/// <summary>
/// End to end: a synthesized transmission as IQ samples goes in, the frame comes out.
/// 端から端まで：合成した送信を IQ サンプルとして入れ、フレームが出てくることを確認する。
/// </summary>
public class ModemTests
{
    private const string Info = "!3540.50N/13945.25E>088/036RTL-AIR test packet";
    private static readonly byte[] Frame = TestSignal.Frame("JA1ZZZ-9", "APRS", ["WIDE1-1", "WIDE2-1"], Info);

    private static void AssertReceived(List<Ax25Frame> frames)
    {
        Ax25Frame frame = Assert.Single(frames);
        Assert.Equal("JA1ZZZ-9", frame.Source.ToString());
        Assert.Equal(Info, frame.InfoText());
    }

    [Theory]
    [InlineData(1.0)]
    // The 2200Hz tone twice as loud (pre-emphasized transmitter) and half as loud.
    // 2200Hz のトーンが 2 倍の大きさ（プリエンファシスをかけた送信機）と、半分の大きさ。
    [InlineData(2.0)]
    [InlineData(0.5)]
    public void Afsk1200IsDecoded(double spaceGain)
    {
        byte[] iq = TestSignal.ToIq(TestSignal.Afsk1200Audio(Frame, spaceGain));
        AssertReceived(TestSignal.Receive(AprsBaud.Afsk1200, iq));
    }

    [Fact]
    public void Afsk1200IsDecodedWhenWeakAndOffFrequency()
    {
        byte[] iq = TestSignal.ToIq(TestSignal.Afsk1200Audio(Frame), amplitude: 16, noise: 20, offsetHz: 1_000);
        AssertReceived(TestSignal.Receive(AprsBaud.Afsk1200, iq));
    }

    [Fact]
    public void Fsk9600IsDecoded()
    {
        byte[] iq = TestSignal.ToIq(TestSignal.Fsk9600Audio(Frame));
        AssertReceived(TestSignal.Receive(AprsBaud.Fsk9600, iq));
    }

    [Fact]
    public void Fsk9600IsDecodedWhenWeakAndOffFrequency()
    {
        byte[] iq = TestSignal.ToIq(TestSignal.Fsk9600Audio(Frame), amplitude: 20, noise: 14, offsetHz: 600);
        AssertReceived(TestSignal.Receive(AprsBaud.Fsk9600, iq));
    }

    [Fact]
    public void TwoTransmissionsInARowAreBothDecoded()
    {
        byte[] first = TestSignal.ToIq(TestSignal.Afsk1200Audio(Frame));
        byte[] second = TestSignal.ToIq(TestSignal.Afsk1200Audio(TestSignal.Frame("JA1YYY", "APRS", [], ">second")), seed: 2);
        List<Ax25Frame> frames = TestSignal.Receive(AprsBaud.Afsk1200, [.. first, .. second]);
        Assert.Equal(["JA1ZZZ-9", "JA1YYY"], frames.Select(f => f.Source.ToString()));
    }

    [Fact]
    public void ChannelExcessTellsATransmissionFromWidebandNoise()
    {
        static double PeakExcess(byte[] iq)
        {
            var baseband = new FmBaseband(7_500, 3_000);
            double peak = double.NegativeInfinity;
            // The first blocks are skipped while the filters fill up.
            // フィルタが満たされるまでの最初のブロックは飛ばす。
            for (int offset = 0, block = 0; offset + 32768 <= iq.Length; offset += 32768, block++)
            {
                baseband.Process(iq.AsSpan(offset, 32768));
                if (block >= 2)
                {
                    peak = Math.Max(peak, baseband.ChannelExcessDb);
                }
            }
            return peak;
        }

        // Noise over the whole band, weak or strong, leaves the channel no stronger than its neighbours.
        // 帯域全体の雑音は、弱くても強くても、チャンネルを隣より強くしない。
        Assert.InRange(PeakExcess(TestSignal.ToIq(new double[480_000], amplitude: 0, noise: 8)), -3, 3);
        Assert.InRange(PeakExcess(TestSignal.ToIq(new double[480_000], amplitude: 0, noise: 30)), -3, 3);
        // A weak transmission on the channel does.
        // チャンネル上の弱い送信は、チャンネルを隣より強くする。
        Assert.True(PeakExcess(TestSignal.ToIq(TestSignal.Afsk1200Audio(Frame), amplitude: 16, noise: 20)) > 8);
    }

    [Theory]
    [InlineData(AprsBaud.Afsk1200)]
    [InlineData(AprsBaud.Fsk9600)]
    public void NoiseAloneGivesNoFrames(AprsBaud baud)
    {
        // Five seconds of noise.
        // 5 秒間の雑音。
        byte[] iq = TestSignal.ToIq(new double[960_000 * 5], amplitude: 0, noise: 20);
        Assert.Empty(TestSignal.Receive(baud, iq));
    }
}
