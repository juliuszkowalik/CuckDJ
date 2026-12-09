using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CuckDJ;

internal sealed class MixPreviewSource : ISampleProvider
{
    private readonly object gate = new();
    private readonly AudioFileReader lead;
    private readonly AudioFileReader follow;
    private readonly ISampleProvider leadSource;
    private readonly double? leadGridStart;
    private readonly double? followGridStart;
    private readonly double leadBpm;
    private readonly double followBpm;
    private ISampleProvider followSource;
    private float[] followBuffer = [];
    private double followStart;
    private long followFrames;
    private int followDelayFrames;
    private double followRate = 1;
    private bool synced;
    private float balance = 0.5f;

    internal MixPreviewSource(AudioFileReader lead, AudioFileReader follow, TrackRecord leadTrack,
        TrackRecord followTrack, double start)
    {
        this.lead = lead;
        this.follow = follow;
        leadSource = ToStereo(lead);
        WaveFormat = leadSource.WaveFormat;
        leadGridStart = leadTrack.BeatGridStart is double leadStart && leadStart >= 0 &&
            leadStart < lead.TotalTime.TotalSeconds ? leadStart : null;
        followGridStart = followTrack.BeatGridStart is double followStart && followStart >= 0 &&
            followStart < follow.TotalTime.TotalSeconds ? followStart : null;
        leadBpm = leadTrack.BeatGridBpm ?? leadTrack.Bpm;
        followBpm = followTrack.BeatGridBpm ?? followTrack.Bpm;
        SeekReader(lead, start);
        ResetFollow(0);
    }

    public WaveFormat WaveFormat { get; }
    internal bool CanSync => leadBpm >= 1 && followBpm >= 1 && leadBpm / followBpm is >= 0.75 and <= 1.25;
    internal bool HasBeatGrids => leadGridStart.HasValue && followGridStart.HasValue;
    internal double LeadPosition
    {
        get { lock (gate) return lead.CurrentTime.TotalSeconds; }
    }

    private double FollowPosition => Math.Min(follow.TotalTime.TotalSeconds,
        followStart + (double)followFrames / WaveFormat.SampleRate * followRate);

    internal void SeekLead(double seconds)
    {
        lock (gate)
        {
            SeekReader(lead, seconds);
            if (synced && HasBeatGrids) AlignFollow(FollowPosition);
        }
    }

    internal void SetSync(bool enabled, bool atStart = false)
    {
        lock (gate)
        {
            var position = FollowPosition;
            synced = enabled && CanSync;
            followRate = synced ? leadBpm / followBpm : 1;
            if (synced && HasBeatGrids && atStart)
            {
                ResetFollow(followGridStart.Value);
                var leadBeat = (lead.CurrentTime.TotalSeconds - leadGridStart.Value) * leadBpm / 60;
                var secondsToBeat = (Math.Ceiling(leadBeat - 1e-9) - leadBeat) * 60 / leadBpm;
                followDelayFrames = (int)Math.Round(Math.Max(0, secondsToBeat) * WaveFormat.SampleRate);
            }
            else if (synced && HasBeatGrids)
                AlignFollow(position);
            else
                ResetFollow(position);
        }
    }

    internal void NudgeFollow(double seconds)
    {
        lock (gate)
        {
            if (followDelayFrames > 0)
            {
                var remainingFrames = followDelayFrames - (int)Math.Round(seconds * WaveFormat.SampleRate);
                if (remainingFrames >= 0)
                {
                    followDelayFrames = remainingFrames;
                    return;
                }

                seconds = -(double)remainingFrames / WaveFormat.SampleRate;
            }

            ResetFollow(FollowPosition + seconds * followRate);
        }
    }

    internal void SetBalance(double value)
    {
        lock (gate) balance = (float)value;
    }

    private void AlignFollow(double position)
    {
        var leadBeat = (lead.CurrentTime.TotalSeconds - leadGridStart.Value) * leadBpm / 60;
        var phase = leadBeat - Math.Floor(leadBeat);
        var followPeriod = 60 / followBpm;
        var beat = Math.Round((position - followGridStart.Value) / followPeriod - phase) + phase;
        var aligned = followGridStart.Value + beat * followPeriod;
        if (aligned < 0) aligned += followPeriod;
        if (aligned > follow.TotalTime.TotalSeconds && aligned >= followPeriod) aligned -= followPeriod;
        ResetFollow(aligned);
    }

    private void ResetFollow(double position)
    {
        SeekReader(follow, position);
        followStart = follow.CurrentTime.TotalSeconds;
        followFrames = 0;
        followDelayFrames = 0;
        var stereo = ToStereo(follow);
        var speedAdjustedRate = (int)Math.Round(stereo.WaveFormat.SampleRate * followRate);
        ISampleProvider source = speedAdjustedRate == stereo.WaveFormat.SampleRate
            ? stereo : new RateTaggedSource(stereo, speedAdjustedRate);
        followSource = speedAdjustedRate == WaveFormat.SampleRate
            ? source : new WdlResamplingSampleProvider(source, WaveFormat.SampleRate);
    }

    private static void SeekReader(AudioFileReader reader, double seconds)
    {
        var frames = (long)(Math.Clamp(seconds, 0, reader.TotalTime.TotalSeconds) * reader.WaveFormat.SampleRate);
        reader.Position = Math.Min(reader.Length, frames * reader.WaveFormat.BlockAlign);
    }

    private static ISampleProvider ToStereo(AudioFileReader reader) => reader.WaveFormat.Channels switch
    {
        1 => new MonoToStereoSampleProvider(reader),
        2 => reader,
        _ => throw new NotSupportedException("Mix preview supports mono and stereo files.")
    };

    public int Read(Span<float> buffer)
    {
        lock (gate)
        {
            var count = buffer.Length;
            if (followBuffer.Length < count) followBuffer = new float[count];
            var leadRead = leadSource.Read(buffer);
            var delayed = Math.Min(followDelayFrames, count / WaveFormat.Channels);
            followDelayFrames -= delayed;
            var delaySamples = delayed * WaveFormat.Channels;
            var followRead = delaySamples < count ? followSource.Read(followBuffer.AsSpan(delaySamples, count - delaySamples)) : 0;
            followFrames += followRead / WaveFormat.Channels;
            var followEnd = delaySamples + followRead;
            var samples = Math.Max(leadRead, followEnd);
            for (var index = 0; index < samples; index++)
            {
                var left = index < leadRead ? buffer[index] * (1 - balance) : 0;
                var right = index >= delaySamples && index < followEnd ? followBuffer[index] * balance : 0;
                buffer[index] = left + right;
            }
            return samples;
        }
    }

    private sealed class RateTaggedSource(ISampleProvider source, int sampleRate) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, source.WaveFormat.Channels);

        public int Read(Span<float> buffer) => source.Read(buffer);
    }
}
