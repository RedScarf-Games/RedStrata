using System;
using System.Collections.Generic;
using RedStrata.Assets;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Assets.Sounds;
using RedStrata.Core.Serialization;

namespace RedStrata.Assets.Pipeline.Processors;

/// <summary>Converts PCM 8/16/24-bit or float32 WAV into the cooked PCM16 layout (12-byte header + interleaved int16 LE).</summary>
public sealed class WavProcessor : IAssetProcessor
{
    private static readonly string[] Exts = [".wav"];

    public string Id => "wav-pcm16";
    public int Version => 1;
    public string Settings => "";
    public IReadOnlyList<string> Extensions => Exts;
    public uint FourCC => AssetTypes.PcmAudio;

    public byte[] Process(ProcessContext context)
    {
        PcmAudioData audio;
        try
        {
            audio = Wav.Decode(context.Source);
        }
        catch (WireFormatException ex)
        {
            throw new AssetProcessException(context.RelativePath, ex.Message, ex);
        }

        short[] samples = audio.Samples;
        var output = new byte[12 + samples.Length * 2];
        ProcessorSupport.PutU32(output, 0, (uint)audio.SampleRate);
        ProcessorSupport.PutU16(output, 4, (ushort)audio.Channels);
        ProcessorSupport.PutU16(output, 6, 16);
        ProcessorSupport.PutU32(output, 8, (uint)audio.FrameCount);
        for (int i = 0; i < samples.Length; i++)
        {
            ProcessorSupport.PutU16(output, 12 + i * 2, (ushort)samples[i]);
        }
        return output;
    }
}
