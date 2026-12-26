extern alias SherpaOnnx;

using System.Text;
using SherpaOnnx::TypeWhisper.Plugin.SherpaOnnx;

namespace TypeWhisper.PluginSystem.Tests;

/// <summary>
///     sherpa-onnx loads the 650 MB encoder twice when the config names no model type, and ends the
///     process when the named type does not fit the model. So the type is named only when the encoder
///     itself says it is a NeMo transducer.
/// </summary>
public sealed class SherpaOnnxParakeetConfigTests : IDisposable
{
    private readonly string _modelDir = Directory.CreateTempSubdirectory("tw-parakeet-config-").FullName;

    // The CPU fallback after a failed GPU load uses the same config.
    [Theory]
    [InlineData("cpu")]
    [InlineData("cuda")]
    [InlineData("migraphx")]
    [InlineData("webgpu")]
    public void CreateParakeetConfig_NemoEncoder_NamesTheModelType(string provider)
    {
        WriteEncoder(("vocab_size", "8192"), ("model_type", "EncDecRNNTBPEModel"), ("feat_dim", "128"));

        var config = SherpaOnnxPlugin.CreateParakeetConfig(_modelDir, provider);

        Assert.Equal("nemo_transducer", config.ModelConfig.ModelType);
        Assert.Equal(provider, config.ModelConfig.Provider);
    }

    // sherpa-onnx then finds the type itself, as before.
    [Theory]
    [InlineData("model_type", "zipformer2")]
    [InlineData("model_type", "EncDecCTCModelBPE")]
    [InlineData("model_type", "EncDecRNNTBPEModel2")]
    [InlineData("comment", "EncDecRNNTBPEModel")]
    public void CreateParakeetConfig_AnyOtherEncoder_LeavesTheModelTypeToSherpa(string key, string value)
    {
        WriteEncoder(("vocab_size", "8192"), (key, value));

        Assert.Empty(SherpaOnnxPlugin.CreateParakeetConfig(_modelDir, "cpu").ModelConfig.ModelType ?? "");
    }

    [Fact]
    public void CreateParakeetConfig_EncoderWithoutMetadata_LeavesTheModelTypeToSherpa()
    {
        WriteEncoder();

        Assert.Empty(SherpaOnnxPlugin.CreateParakeetConfig(_modelDir, "cpu").ModelConfig.ModelType ?? "");
    }

    public void Dispose() => Directory.Delete(_modelDir, recursive: true);

    // The outer framing of an ONNX file: ir_version, graph, opset_import, then metadata_props.
    private void WriteEncoder(params (string Key, string Value)[] metadata) =>
        File.WriteAllBytes(
            Path.Join(_modelDir, "encoder.int8.onnx"),
            [
                0x08, 0x09,
                .. Field(7, new byte[100]),
                .. Field(8, [0x10, 0x11]),
                .. metadata.SelectMany(entry => Field(
                    14,
                    [.. Field(1, Encoding.UTF8.GetBytes(entry.Key)), .. Field(2, Encoding.UTF8.GetBytes(entry.Value))]
                )),
            ]
        );

    private static byte[] Field(int field, byte[] content) =>
        [(byte)((field << 3) | 2), checked((byte)content.Length), .. content];
}
