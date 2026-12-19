using System.Runtime.InteropServices;
using System.Text;
using Vortice.SPIRV;
using Vortice.SpirvCross;
using static Vortice.SpirvCross.SpirvCrossApi;

namespace Kettle.Pipeline.Shaders;

/// <summary>
/// Turns SPIR-V into Metal Shading Language with SPIRV-Cross, placing every resource where SDL3 GPU's Metal back end
/// looks for it. SDL's SPIR-V layout is: textures and storage in set 0 (vertex) or 2 (fragment) — sampled textures,
/// then storage textures, then storage buffers, numbered from 0 — and uniform buffers in set 1 or 3. Its Metal layout
/// is: <c>[[texture(n)]]</c> sampled then storage textures, <c>[[sampler(n)]]</c> beside each sampled texture, and
/// <c>[[buffer(n)]]</c> uniform buffers then storage buffers (vertex buffers start at 14, through <c>[[stage_in]]</c>).
/// </summary>
public static unsafe class Msl
{
    /// <summary>Part of every MSL cache key: change it when the translation changes.</summary>
    public const string Version = "spirv-cross-msl-1";

    /// <summary>MSL 2.1: macOS 10.14 and iOS 12, older than anything .NET 10 runs on.</summary>
    const uint MslVersion = 2 * 10000 + 1 * 100;

    public static string FromSpirv(ReadOnlySpan<byte> spirv, bool ios = false)
    {
        if (spirv.Length < 20 || spirv.Length % 4 != 0 || MemoryMarshal.Read<uint>(spirv) != 0x07230203u)
            throw new FormatException("not SPIR-V");
        spvc_context ctx;
        Ok(spvc_context_create(&ctx), default, "context");
        try
        {
            spvc_parsed_ir ir;
            fixed (byte* p = spirv) Ok(spvc_context_parse_spirv(ctx, (uint*)p, (nuint)(spirv.Length / 4), &ir), ctx, "parse");
            spvc_compiler compiler;
            Ok(spvc_context_create_compiler(ctx, Backend.MSL, ir, CaptureMode.TakeOwnership, &compiler), ctx, "compiler");

            spvc_compiler_options options;
            Ok(spvc_compiler_create_compiler_options(compiler, &options), ctx, "options");
            Ok(spvc_compiler_options_set_uint(options, CompilerOption.MSLVersion, MslVersion), ctx, "MSL version");
            Ok(spvc_compiler_options_set_uint(options, CompilerOption.MSLPlatform, (uint)(ios ? MSLPlatform.IOS : MSLPlatform.MACOS)), ctx, "platform");
            Ok(spvc_compiler_install_compiler_options(compiler, options), ctx, "install options");

            spvc_resources resources;
            Ok(spvc_compiler_create_shader_resources(compiler, &resources), ctx, "resources");
            var model = spvc_compiler_get_execution_model(compiler);
            var sampled = spvc_resources_get_resource_list_for_type(resources, ResourceType.SampledImage);
            var images = spvc_resources_get_resource_list_for_type(resources, ResourceType.StorageImage);
            // HLSL's Texture2D and SamplerState come through DXC as separate images and samplers
            var separateImages = spvc_resources_get_resource_list_for_type(resources, ResourceType.SeparateImage);
            var separateSamplers = spvc_resources_get_resource_list_for_type(resources, ResourceType.SeparateSamplers);
            var uniforms = spvc_resources_get_resource_list_for_type(resources, ResourceType.UniformBuffer);
            var storage = spvc_resources_get_resource_list_for_type(resources, ResourceType.StorageBuffer);
            uint textures = (uint)(sampled.Length + images.Length + separateImages.Length);

            foreach (var r in sampled) Bind(compiler, ctx, model, r, buffer: 0, texture: B(compiler, r), sampler: B(compiler, r));
            foreach (var r in images) Bind(compiler, ctx, model, r, buffer: 0, texture: B(compiler, r), sampler: 0);
            foreach (var r in separateImages) Bind(compiler, ctx, model, r, buffer: 0, texture: B(compiler, r), sampler: 0);
            foreach (var r in separateSamplers) Bind(compiler, ctx, model, r, buffer: 0, texture: 0, sampler: B(compiler, r));
            foreach (var r in uniforms) Bind(compiler, ctx, model, r, buffer: B(compiler, r), texture: 0, sampler: 0);
            foreach (var r in storage)
            {
                uint b = B(compiler, r);
                if (b < textures) throw new FormatException($"storage buffer {r.GetName()} at binding {b}, before the {textures} textures SDL puts first");
                Bind(compiler, ctx, model, r, buffer: (uint)uniforms.Length + b - textures, texture: 0, sampler: 0);
            }

            byte* source;
            Ok(spvc_compiler_compile(compiler, &source), ctx, "compile");
            return Marshal.PtrToStringUTF8((nint)source);
        }
        finally { spvc_context_destroy(ctx); }
    }

    public static byte[] FromSpirvBytes(ReadOnlySpan<byte> spirv, bool ios = false) => Encoding.UTF8.GetBytes(FromSpirv(spirv, ios));

    static uint B(spvc_compiler c, spvc_reflected_resource r) => spvc_compiler_get_decoration(c, r.id, SpvDecoration.Binding);

    static void Bind(spvc_compiler c, spvc_context ctx, SpvExecutionModel model, spvc_reflected_resource r, uint buffer, uint texture, uint sampler)
    {
        spvc_msl_resource_binding b;
        spvc_msl_resource_binding_init(&b);
        b.stage = model;
        b.desc_set = spvc_compiler_get_decoration(c, r.id, SpvDecoration.DescriptorSet);
        b.binding = B(c, r);
        b.msl_buffer = buffer; b.msl_texture = texture; b.msl_sampler = sampler;
        Ok(spvc_compiler_msl_add_resource_binding(c, &b), ctx, "binding " + r.GetName());
    }

    static void Ok(Result r, spvc_context ctx, string what)
    {
        if (r == Result.Success) return;
        string why = ctx.Equals(default(spvc_context)) ? r.ToString() : spvc_context_get_last_error_string(ctx);
        throw new FormatException($"SPIR-V to MSL ({what}): {why}");
    }
}
