using MuwaniFrames.Core.Engine;
using Xunit;

namespace MuwaniFrames.Tests;

public sealed class FfprobeAndProgressParserTests
{
    [Fact]
    public void FfprobeParser_ParsesFractionalFpsResolutionDurationAndAudio()
    {
        const string sampleJson = """
        {
          "streams": [
            {
              "codec_type": "video",
              "codec_name": "h264",
              "width": 1920,
              "height": 1080,
              "pix_fmt": "yuv420p",
              "avg_frame_rate": "60000/1001",
              "r_frame_rate": "60/1"
            },
            {
              "codec_type": "audio",
              "codec_name": "aac",
              "bit_rate": "192000"
            }
          ],
          "format": {
            "duration": "18.400000",
            "size": "44669337"
          }
        }
        """;

        var info = FfprobeParser.Parse(sampleJson, "valorant.mp4");

        Assert.Equal(1920, info.Width);
        Assert.Equal(1080, info.Height);
        Assert.Equal(59.94, info.FrameRate, precision: 2);
        Assert.Equal(18.4, info.Duration.TotalSeconds, precision: 2);
        Assert.True(info.HasAudio);
        Assert.Equal("aac", info.AudioCodec);
        Assert.Equal(192, info.AudioBitrateKbps);
        Assert.Contains("1920x1080", info.FormatMetadataStrip());
        Assert.Contains("42.6 MB", info.FormatMetadataStrip());
    }

    [Fact]
    public void ProgressParser_ParsesOutTimeUsStderrTimeAndTimecodeInputs()
    {
        Assert.Equal(TimeSpan.FromSeconds(4.25), ProgressParser.TryParseFfmpegProgressLine("out_time_us=4250000"));
        Assert.Equal(new TimeSpan(0, 0, 1, 12, 340), ProgressParser.TryParseFfmpegProgressLine("frame=720 fps=120 time=00:01:12.34 bitrate=12000kbits/s"));

        Assert.True(ProgressParser.TryParseTimecodeInput("01:15.250", out var parsed));
        Assert.Equal(TimeSpan.FromSeconds(75.25), parsed);

        var eta = ProgressParser.EstimateEta(0.5, TimeSpan.FromSeconds(10));
        Assert.NotNull(eta);
        Assert.Equal(10.0, eta!.Value.TotalSeconds, precision: 1);
    }
}
