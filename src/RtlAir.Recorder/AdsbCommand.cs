using System.Globalization;
using RtlAir.Adsb;
using RtlAir.Device;

namespace RtlAir.Recorder;

/// <summary>
/// Trial ADS-B reception from the command line: RtlAir.Recorder adsb [seconds=30] [gain_dB=49.6]
/// コマンドラインから ADS-B を試験受信する：RtlAir.Recorder adsb [秒数=30] [ゲインdB=49.6]
/// </summary>
public static class AdsbCommand
{
    // The reference point is Tokyo Station; it is only used to recover aircraft positions, so being off by a few tens of kilometres has no effect.
    // 基準点は東京駅。航空機の位置を復元するためだけに使うので、数十キロずれていても影響はない。
    private static readonly GeoPoint Reference = new(35.681, 139.767);

    public static int Run(string[] args)
    {
        double seconds = args.Length > 1 ? double.Parse(args[1], CultureInfo.InvariantCulture) : 30;
        double gainDb = args.Length > 2 ? double.Parse(args[2], CultureInfo.InvariantCulture) : 49.6;

        var demodulator = new ModeSDemodulator();
        var tracker = new AircraftTracker(Reference);

        using RtlSdrDevice device = RtlSdrDevice.Open();
        device.SampleRateHz = ModeSDemodulator.SampleRateHz;
        device.CenterFrequencyHz = 1_090_000_000;
        device.SetManualGain(gainDb);
        Console.WriteLine($"1090 MHz, {device.SampleRateHz} S/s, gain {device.TunerGainDb:F1} dB, {seconds:F0} s ...");

        device.Start(iq => demodulator.Process(iq, frame =>
        {
            if (AdsbDecoder.Decode(frame) is { } message)
            {
                tracker.Update(message, DateTime.UtcNow);
            }
        }));
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        device.Stop();

        IReadOnlyList<Aircraft> aircraft = tracker.Snapshot(DateTime.UtcNow);
        Console.WriteLine($"preambles: {demodulator.PreamblesDetected}, valid frames: {demodulator.FramesDecoded}, aircraft: {aircraft.Count}");
        Console.WriteLine("ICAO    callsign  alt(ft)  spd(kt)  trk   lat       lon        dist(km)  msgs");
        foreach (Aircraft a in aircraft.OrderByDescending(a => a.MessageCount))
        {
            string distance = a.Position is { } p ? p.DistanceKmTo(Reference).ToString("F0", CultureInfo.InvariantCulture) : "";
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{a.IcaoHex}  {a.Callsign ?? "",-8}  {a.AltitudeFeet,7}  {a.GroundSpeedKnots,7:F0}  {a.TrackDegrees,4:F0}  {a.Position?.Latitude,8:F4}  {a.Position?.Longitude,9:F4}  {distance,8}  {a.MessageCount,4}"));
        }
        return 0;
    }
}
