namespace RtlAir.Aprs;

/// <summary>
/// Recovers the bit timing from a signal that is positive for one level and negative for the other.
/// A phase counter runs at the bit rate; every zero crossing pulls it a little toward the crossing,
/// and one bit is read in the middle between two expected crossings.
/// 一方のレベルで正、もう一方で負になる信号から、ビットのタイミングを復元する。
/// 位相カウンタをビットレートで進め、ゼロ交差のたびに少しだけ交差の位置へ引き寄せる。
/// 予想される交差と交差の中間でビットを 1 つ読み取る。
/// </summary>
internal sealed class BitClock(double samplesPerBit, double gain)
{
    private readonly double _step = 1 / samplesPerBit;
    // Runs from -0.5 to 0.5. Crossings are expected at 0, and a bit is read at 0.5.
    // -0.5 から 0.5 まで進む。交差は 0 で起きるはずで、ビットは 0.5 で読み取る。
    private double _phase;
    private float _previous;

    /// <returns>
    /// True when a bit was read into <paramref name="bit"/>.
    /// <paramref name="bit"/> にビットを読み取ったとき true。
    /// </returns>
    public bool Process(float sample, out bool bit)
    {
        double before = _phase;
        double after = before + _step;
        bool ready = false;
        bit = false;
        if (after >= 0.5)
        {
            // The reading point falls between the previous sample and this one, so interpolate.
            // 読み取り点は前のサンプルと今のサンプルの間にあるので、補間する。
            float fraction = (float)((0.5 - before) / _step);
            bit = _previous + fraction * (sample - _previous) > 0;
            ready = true;
            after -= 1;
        }
        if (sample > 0 != _previous > 0)
        {
            double crossing = before + _previous / (_previous - sample) * _step;
            if (crossing >= 0.5)
            {
                crossing -= 1;
            }
            after -= crossing * gain;
        }
        _phase = after;
        _previous = sample;
        return ready;
    }
}
