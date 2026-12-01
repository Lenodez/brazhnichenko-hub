using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public sealed class GenerationMetadataServiceTests
{
    [Fact]
    public void GetSidecarPath_AppendsMetaJsonAndHandlesEmptyInput()
    {
        Assert.Equal("", GenerationMetadataService.GetSidecarPath(""));
        Assert.Equal("", GenerationMetadataService.GetSidecarPath("   "));
        Assert.Equal(@"C:\media\shot.png.meta.json", GenerationMetadataService.GetSidecarPath(@"C:\media\shot.png"));
    }

    [Fact]
    public void SaveAndTryRead_SidecarRoundTrip_PreservesAllFieldsAndCyrillic()
    {
        using var tmp = new TempDirScope();
        string mediaPath = tmp.FilePath("scene_01.mp4");
        var created = new DateTime(2026, 11, 20, 14, 30, 0, DateTimeKind.Utc);

        var original = new GenerationMetadata
        {
            Kind = "video",
            Prompt = "Кинематографичный закат над горами, плавный пролёт дрона",
            Engine = "wan14b_fp8",
            Size = "832x480",
            Seed = 42424242,
            DurationSec = 5,
            LoraHigh = "cinematic_high.safetensors",
            LoraHighStrength = 0.85,
            LoraLow = "cinematic_low.safetensors",
            LoraLowStrength = 0.65,
            RefImagePath = @"D:\refs\start.png",
            EndImagePath = @"D:\refs\end.png",
            CreatedUtc = created
        };

        GenerationMetadataService.Save(mediaPath, original);

        string sidecar = GenerationMetadataService.GetSidecarPath(mediaPath);
        Assert.True(File.Exists(sidecar));

        var loaded = GenerationMetadataService.TryRead(mediaPath);
        Assert.NotNull(loaded);
        Assert.Equal(original.Kind, loaded!.Kind);
        Assert.Equal(original.Prompt, loaded.Prompt);
        Assert.Equal(original.Engine, loaded.Engine);
        Assert.Equal(original.Size, loaded.Size);
        Assert.Equal(original.Seed, loaded.Seed);
        Assert.Equal(original.DurationSec, loaded.DurationSec);
        Assert.Equal(original.LoraHigh, loaded.LoraHigh);
        Assert.Equal(original.LoraHighStrength, loaded.LoraHighStrength, precision: 3);
        Assert.Equal(original.LoraLow, loaded.LoraLow);
        Assert.Equal(original.LoraLowStrength, loaded.LoraLowStrength, precision: 3);
        Assert.Equal(original.RefImagePath, loaded.RefImagePath);
        Assert.Equal(original.EndImagePath, loaded.EndImagePath);
        Assert.Equal(original.CreatedUtc, loaded.CreatedUtc);
    }

    [Fact]
    public void TryRead_ParsesComfyUiPromptFromPngTextChunk()
    {
        using var tmp = new TempDirScope();
        string pngPath = tmp.FilePath("comfy_flux3.png");

        var comfyPrompt = new
        {
            n1 = new
            {
                class_type = "UNETLoader",
                inputs = new { unet_name = "flux3-image-klein-int8-convrot.safetensors" }
            },
            n2 = new
            {
                class_type = "CLIPTextEncode",
                inputs = new { text = "A serene cyberpunk alley in rain, 8k photo" }
            },
            n3 = new
            {
                class_type = "CLIPTextEncode",
                inputs = new { text = "blurry, low quality, watermark" }
            },
            n4 = new
            {
                class_type = "EmptyLatentImage",
                inputs = new { width = 1024, height = 768 }
            },
            n5 = new
            {
                class_type = "LoraLoaderModelOnly",
                inputs = new { lora_name = "wan2.2_t2v_lightx2v_4steps_lora_v1.1_high_noise.safetensors", strength_model = 1.0 }
            },
            n6 = new
            {
                class_type = "LoraLoader",
                inputs = new { lora_name = "custom_film_grain.safetensors", strength_model = 0.6 }
            },
            n7 = new
            {
                class_type = "KSampler",
                inputs = new
                {
                    seed = 987654321L,
                    positive = new object[] { "n2", 0 },
                    negative = new object[] { "n3", 0 }
                }
            }
        };

        string promptJson = JsonSerializer.Serialize(comfyPrompt);
        WriteSyntheticPngWithTextChunk(pngPath, 512, 512, "tEXt", "prompt", promptJson);

        var meta = GenerationMetadataService.TryRead(pngPath);
        Assert.NotNull(meta);
        Assert.Equal("photo", meta!.Kind);
        Assert.Equal("A serene cyberpunk alley in rain, 8k photo", meta.Prompt);
        Assert.Equal("flux3", meta.Engine);
        Assert.Equal("1024x768", meta.Size);
        Assert.Equal(987654321L, meta.Seed);
        Assert.Equal("custom_film_grain.safetensors", meta.LoraHigh);
        Assert.Equal(0.6, meta.LoraHighStrength, precision: 3);
    }

    [Fact]
    public void TryRead_PngFallbackUsesIhdrDimensionsAndNoiseSeedAndITxt()
    {
        using var tmp = new TempDirScope();
        string pngPath = tmp.FilePath("comfy_zimage_itxt.png");

        var comfyPrompt = new
        {
            u1 = new
            {
                class_type = "UNETLoader",
                inputs = new { unet_name = "z_image_turbo_bf16.safetensors" }
            },
            t1 = new
            {
                class_type = "CLIPTextEncode",
                inputs = new { prompt = "Уютный домик в зимнем лесу" }
            },
            s1 = new
            {
                class_type = "RandomNoise",
                inputs = new { noise_seed = 1337L }
            }
        };

        WriteSyntheticPngWithTextChunk(pngPath, 1280, 720, "iTXt", "prompt", JsonSerializer.Serialize(comfyPrompt));

        var meta = GenerationMetadataService.TryRead(pngPath);
        Assert.NotNull(meta);
        Assert.Equal("Уютный домик в зимнем лесу", meta!.Prompt);
        Assert.Equal("zimage", meta.Engine);
        Assert.Equal("1280x720", meta.Size);
        Assert.Equal(1337L, meta.Seed);
    }

    [Fact]
    public void TryRead_PrefersSidecarOverPngChunk()
    {
        using var tmp = new TempDirScope();
        string pngPath = tmp.FilePath("both.png");

        string promptJson = JsonSerializer.Serialize(new
        {
            t1 = new { class_type = "CLIPTextEncode", inputs = new { text = "PNG prompt" } },
            s1 = new { class_type = "KSampler", inputs = new { seed = 111L, positive = new object[] { "t1", 0 } } }
        });
        WriteSyntheticPngWithTextChunk(pngPath, 1024, 1024, "tEXt", "prompt", promptJson);

        GenerationMetadataService.Save(pngPath, new GenerationMetadata
        {
            Kind = "photo",
            Prompt = "Sidecar prompt wins",
            Engine = "qwen21",
            Size = "1024x1024",
            Seed = 222L
        });

        var meta = GenerationMetadataService.TryRead(pngPath);
        Assert.NotNull(meta);
        Assert.Equal("Sidecar prompt wins", meta!.Prompt);
        Assert.Equal("qwen21", meta.Engine);
        Assert.Equal(222L, meta.Seed);
    }

    [Fact]
    public void TryRead_ReturnsNullForMissingOrInvalidFiles()
    {
        using var tmp = new TempDirScope();
        Assert.Null(GenerationMetadataService.TryRead(""));
        Assert.Null(GenerationMetadataService.TryRead(tmp.FilePath("does_not_exist.png")));

        string junkPng = tmp.FilePath("junk.png");
        File.WriteAllText(junkPng, "not a png at all");
        Assert.Null(GenerationMetadataService.TryRead(junkPng));
    }

    [Fact]
    public void DeleteSidecarIfExists_RemovesFileAndIsIdempotent()
    {
        using var tmp = new TempDirScope();
        string mediaPath = tmp.FilePath("to_delete.png");
        string sidecarPath = GenerationMetadataService.GetSidecarPath(mediaPath);

        GenerationMetadataService.Save(mediaPath, new GenerationMetadata { Prompt = "Temp" });
        Assert.True(File.Exists(sidecarPath));

        GenerationMetadataService.DeleteSidecarIfExists(mediaPath);
        Assert.False(File.Exists(sidecarPath));

        // Second call and empty call must not throw
        GenerationMetadataService.DeleteSidecarIfExists(mediaPath);
        GenerationMetadataService.DeleteSidecarIfExists("");
    }

    // ---- Helper to build a minimal valid PNG with IHDR + tEXt/iTXt + IEND ----
    private static void WriteSyntheticPngWithTextChunk(
        string path, int width, int height, string chunkType, string keyword, string text)
    {
        using var ms = new MemoryStream();
        // PNG signature
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        // IHDR (13 bytes)
        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4, 4), (uint)height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 2; // RGB
        WriteChunk(ms, "IHDR", ihdr);

        // Text chunk
        byte[] textPayload;
        if (chunkType == "tEXt")
        {
            byte[] keyBytes = Encoding.Latin1.GetBytes(keyword);
            byte[] valBytes = Encoding.UTF8.GetBytes(text);
            textPayload = new byte[keyBytes.Length + 1 + valBytes.Length];
            keyBytes.CopyTo(textPayload, 0);
            textPayload[keyBytes.Length] = 0;
            valBytes.CopyTo(textPayload, keyBytes.Length + 1);
        }
        else // iTXt uncompressed: keyword\0 + compFlag(0) + compMethod(0) + langTag\0 + translatedKey\0 + utf8text
        {
            byte[] keyBytes = Encoding.Latin1.GetBytes(keyword);
            byte[] valBytes = Encoding.UTF8.GetBytes(text);
            textPayload = new byte[keyBytes.Length + 1 + 2 + 1 + 1 + valBytes.Length];
            int pos = 0;
            keyBytes.CopyTo(textPayload, pos); pos += keyBytes.Length;
            textPayload[pos++] = 0; // nul after keyword
            textPayload[pos++] = 0; // compression flag = 0
            textPayload[pos++] = 0; // compression method = 0
            textPayload[pos++] = 0; // empty language tag + nul
            textPayload[pos++] = 0; // empty translated keyword + nul
            valBytes.CopyTo(textPayload, pos);
        }
        WriteChunk(ms, chunkType, textPayload);

        // IEND
        WriteChunk(ms, "IEND", []);

        File.WriteAllBytes(path, ms.ToArray());
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenBuf, (uint)data.Length);
        s.Write(lenBuf);
        s.Write(Encoding.ASCII.GetBytes(type));
        if (data.Length > 0) s.Write(data);
        // 4-byte placeholder CRC (GenerationMetadataService skips CRC without validating)
        s.Write([0, 0, 0, 0]);
    }
}
