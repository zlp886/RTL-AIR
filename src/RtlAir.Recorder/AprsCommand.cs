using System.Globalization;
using RtlAir.Aprs;
using RtlAir.Device;

namespace RtlAir.Recorder;

/// <summary>
/// Trial APRS reception from the command line:
///   RtlAir.Recorder aprs [seconds=120] [1200|9600=1200] [gain_dB=40.2] [frequency_MHz] [--save]
///   RtlAir.Recorder aprs-file path [1200|9600=1200]
/// Without a frequency, the usual one in Japan for that speed is used: 144.64MHz for 1200 and 144.66MHz for 9600.
/// With --save, the IQ samples of every transmission are written to the recordings folder, to be examined later with aprs-file.
/// コマンドラインから APRS を試験受信する：
///   RtlAir.Recorder aprs [秒数=120] [1200|9600=1200] [ゲインdB=40.2] [周波数MHz] [--save]
///   RtlAir.Recorder aprs-file パス [1200|9600=1200]
/// 周波数を省略すると、その速度で日本で一般的な周波数を使う：1200 は 144.64MHz、9600 は 144.66MHz。
/// --save を付けると、送信ごとの IQ サンプルを recordings フォルダーに書き出す。後で aprs-file で調べるためのもの。
/// </summary>
public static class AprsCommand
{
    public static int Run(string[] args)
    {
        bool save = args.Contains("--save");
        args = [.. args.Where(a => a != "--save")];
        double seconds = args.Length > 1 ? double.Parse(args[1], CultureInfo.InvariantCulture) : 120;
        AprsBaud baud = ParseBaud(args, 2);
        double gainDb = args.Length > 3 ? double.Parse(args[3], CultureInfo.InvariantCulture) : 40.2;
        double frequencyMhz = args.Length > 4
            ? double.Parse(args[4], CultureInfo.InvariantCulture)
            : baud == AprsBaud.Afsk1200 ? 144.64 : 144.66;

        using RtlSdrDevice device = RtlSdrDevice.Open();
        device.SampleRateHz = AprsDemodulator.SampleRateHz;
        device.CenterFrequencyHz = (uint)(Math.Round(frequencyMhz * 1e6) + AprsDemodulator.HardwareOffsetHz);
        device.SetManualGain(gainDb);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{frequencyMhz:F3} MHz, {(baud == AprsBaud.Afsk1200 ? 1200 : 9600)} bit/s, gain {device.TunerGainDb:F1} dB, {seconds:F0} s ..."));

        string? savePrefix = null;
        if (save)
        {
            Directory.CreateDirectory("recordings");
            savePrefix = Path.Combine("recordings", string.Create(CultureInfo.InvariantCulture, $"aprs_{frequencyMhz:F2}MHz_"));
        }
        var monitor = new Monitor(baud, () => DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), savePrefix);
        device.Start(monitor.Process);
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        device.Stop();
        monitor.PrintSummary();
        return 0;
    }

    /// <summary>
    /// Runs a saved IQ file through the same decoding as live reception.
    /// 保存した IQ ファイルを、受信時と同じ復号に通す。
    /// </summary>
    public static int RunFile(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: RtlAir.Recorder aprs-file path [1200|9600]");
            return 1;
        }
        byte[] iq = File.ReadAllBytes(args[1]);
        long position = 0;
        var monitor = new Monitor(ParseBaud(args, 2),
            () => string.Create(CultureInfo.InvariantCulture, $"{position / 2.0 / AprsDemodulator.SampleRateHz,8:F2}s"), savePrefix: null);
        for (; position < iq.Length; position += RtlSdrDevice.BlockLength)
        {
            monitor.Process(iq.AsSpan((int)position, (int)Math.Min(RtlSdrDevice.BlockLength, iq.Length - position)));
        }
        monitor.PrintSummary();
        return 0;
    }

    private static AprsBaud ParseBaud(string[] args, int index) =>
        args.Length > index && args[index] == "9600" ? AprsBaud.Fsk9600 : AprsBaud.Afsk1200;

    /// <summary>
    /// Decodes blocks of IQ and prints what it finds. Transmissions are also reported when nothing could be decoded
    /// from them, to tell "nobody is transmitting" apart from "there is a signal but no packet comes out".
    /// A transmission is a stretch where the channel power stays well above the noise floor.
    /// IQ のブロックを復号し、見つけたものを表示する。何も復号できなかった送信も報告する。
    /// 「誰も送信していない」のか「信号はあるのにパケットが出てこない」のかを区別するため。
    /// チャンネルの電力がノイズフロアを十分に上回っている区間を、1 回の送信とみなす。
    /// </summary>
    private sealed class Monitor(AprsBaud baud, Func<string> timestamp, string? savePrefix)
    {
        private const double StartDb = 6, EndDb = 3;
        private const double BlockSeconds = RtlSdrDevice.BlockLength / 2.0 / AprsDemodulator.SampleRateHz;
        // Anything shorter than this is a click, not a transmission.
        // これより短いものは送信ではなく、ただのクリックノイズ。
        private const double MinSeconds = 0.1;
        // How much is kept before and after a transmission when saving, and the most that is saved of one transmission.
        // 保存するときに送信の前後に残す量と、1 回の送信について保存する上限。
        private const int PaddingBlocks = 16, MaxSavedBlocks = 1200;

        private readonly AprsDemodulator _demodulator = new(baud);
        private readonly StationTracker _tracker = new();
        private readonly Queue<byte[]> _before = new();
        private List<byte[]>? _capture;
        private int _captureTail;
        private bool _captureWorthSaving;
        private double _floorDb = double.NaN, _peakDb, _noiseDbfs = double.NaN;
        private int _burstBlocks, _bursts, _silentBursts, _saved;
        private long _framesAtBurstStart, _other;

        public void Process(ReadOnlySpan<byte> iq)
        {
            _demodulator.Process(iq, frame =>
            {
                if (AprsPacket.FromFrame(frame) is not { } packet)
                {
                    _other++;
                    return;
                }
                _tracker.Update(packet, DateTime.UtcNow);
                Console.WriteLine($"{timestamp()}  {packet}");
            });

            // Compared with the neighbouring frequencies, not with the channel's own past: interference that raises
            // the whole band at once would otherwise look like a transmission.
            // チャンネル自身の過去とではなく、隣の周波数と比べる。そうしないと、帯域全体を一度に持ち上げる
            // 干渉が送信のように見えてしまう。
            double powerDb = _demodulator.ChannelExcessDb;
            _noiseDbfs = double.IsNaN(_noiseDbfs)
                ? _demodulator.ChannelPowerDbfs
                : Math.Min(_noiseDbfs + 0.001, _demodulator.ChannelPowerDbfs);
            if (double.IsNaN(_floorDb))
            {
                _floorDb = powerDb;
            }
            bool ended = false;
            if (_burstBlocks == 0)
            {
                if (powerDb > _floorDb + StartDb)
                {
                    _burstBlocks = 1;
                    _peakDb = powerDb;
                    _framesAtBurstStart = _demodulator.FramesDecoded;
                }
                else
                {
                    // Follows a falling floor quickly and a rising one slowly.
                    // フロアが下がるときは速く、上がるときはゆっくり追従する。
                    _floorDb += (powerDb < _floorDb ? 0.2 : 0.01) * (powerDb - _floorDb);
                }
            }
            else if (powerDb > _floorDb + EndDb)
            {
                _burstBlocks++;
                _peakDb = Math.Max(_peakDb, powerDb);
            }
            else
            {
                ended = true;
            }

            if (savePrefix is not null)
            {
                Save(iq, ended && _burstBlocks * BlockSeconds >= MinSeconds);
            }
            if (ended)
            {
                if (_burstBlocks * BlockSeconds >= MinSeconds)
                {
                    _bursts++;
                    if (_demodulator.FramesDecoded == _framesAtBurstStart)
                    {
                        _silentBursts++;
                        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                            $"{timestamp()}  (signal for {_burstBlocks * BlockSeconds:F2} s, {_peakDb - _floorDb:F0} dB above the neighbouring frequencies, no packet decoded)"));
                    }
                }
                _burstBlocks = 0;
            }
        }

        private void Save(ReadOnlySpan<byte> iq, bool transmissionEnded)
        {
            byte[] block = iq.ToArray();
            if (_capture is null)
            {
                if (_burstBlocks > 0)
                {
                    _capture = [.. _before, block];
                    _before.Clear();
                    _captureWorthSaving = false;
                    _captureTail = 0;
                }
                else
                {
                    _before.Enqueue(block);
                    if (_before.Count > PaddingBlocks)
                    {
                        _before.Dequeue();
                    }
                }
                return;
            }

            if (_capture.Count < MaxSavedBlocks)
            {
                _capture.Add(block);
            }
            _captureWorthSaving |= transmissionEnded;
            // Another transmission may follow right away; the file is closed only after a quiet stretch.
            // すぐに次の送信が続くことがある。静かな区間が続いてから初めてファイルを閉じる。
            _captureTail = _burstBlocks > 0 && !transmissionEnded ? 0 : _captureTail + 1;
            if (_captureTail < PaddingBlocks)
            {
                return;
            }
            if (_captureWorthSaving)
            {
                string path = string.Create(CultureInfo.InvariantCulture, $"{savePrefix}{DateTime.Now:yyyyMMdd_HHmmss}.cu8");
                using (FileStream file = File.Create(path))
                {
                    foreach (byte[] saved in _capture)
                    {
                        file.Write(saved);
                    }
                }
                _saved++;
                Console.WriteLine($"{timestamp()}  saved {path} ({_capture.Count * BlockSeconds:F1} s)");
            }
            _capture = null;
        }

        public void PrintSummary()
        {
            IReadOnlyList<Station> stations = _tracker.Snapshot(DateTime.UtcNow);
            Console.WriteLine();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"noise floor: {_noiseDbfs:F1} dBFS, transmissions seen: {_bursts} (without a decoded packet: {_silentBursts}){(savePrefix is null ? "" : $", files saved: {_saved}")}"));
            Console.WriteLine($"frames: {_demodulator.FramesDecoded} (not APRS: {_other}), stations: {stations.Count}");
            Console.WriteLine("station    type       lat       lon        crs  spd(kt)  alt(ft)  pkts  comment");
            foreach (Station s in stations.OrderByDescending(s => s.PacketCount))
            {
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{s.Name,-9}  {s.LastType,-9}  {s.Latitude,8:F4}  {s.Longitude,9:F4}  {s.CourseDegrees,3:F0}  {s.SpeedKnots,7:F0}  {s.AltitudeFeet,7:F0}  {s.PacketCount,4}  {s.Comment}"));
            }
        }
    }
}
