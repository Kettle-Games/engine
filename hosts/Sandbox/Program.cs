using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Kettle;
using Kettle.Render;
using SDL;
using Vortice.Dxc;
using static SDL.SDL3;

// M0 sandbox: SDL3 GPU, a lit cube, headless screenshot.
unsafe
{
    var opt = EngineOptions.Parse(args);
    Log.Open("logs");
    using var dev = new GpuDevice(opt.Headless, opt.Width, opt.Height, "Kettle Sandbox");

    const string hlsl = @"
cbuffer Draw : register(b0, space1) { float4x4 mvp; float4x4 model; };
struct VIn { float3 pos : TEXCOORD4; float3 nrm : TEXCOORD5; float4 col : TEXCOORD7; };
struct VOut { float4 pos : SV_Position; float3 nrm : TEXCOORD0; float4 col : TEXCOORD1; };
VOut vs(VIn i) { VOut o; o.pos = mul(mvp, float4(i.pos, 1)); o.nrm = mul((float3x3)model, i.nrm); o.col = i.col; return o; }
float4 ps(VOut i) : SV_Target {
    float3 L = normalize(float3(0.4, 0.8, -0.5));
    float d = saturate(dot(normalize(i.nrm), L));
    return float4(i.col.rgb * (0.25 + 0.75 * d), 1);
}";
    byte[] Compile(DxcShaderStage stage, string entry)
    {
        using var r = DxcCompiler.Compile(stage, hlsl, entry, new DxcCompilerOptions { ShaderModel = DxcShaderModel.Model6_0 });
        if (r.GetStatus().Failure) throw new Exception(r.GetErrors());
        return r.GetObjectBytecodeArray();
    }
    using var vs = new GpuShader(dev, Compile(DxcShaderStage.Vertex, "vs"), false, "vs", 0, 1);
    using var ps = new GpuShader(dev, Compile(DxcShaderStage.Pixel, "ps"), true, "ps", 0, 0);
    var targets = new TargetFormats { Color0 = GpuDevice.BackbufferFormat, ColorCount = 1, Depth = GpuDevice.DepthFormat, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 };
    using var pipe = new GpuPipeline(dev, vs, ps, VertexLayout.Mesh, RenderState.Opaque, targets);

    // Cube: 24 verts, clockwise front faces (Unity convention, left-handed).
    var verts = new MeshVertex[24]; var idx = new ushort[36];
    Vector3[] n = { new(1,0,0), new(-1,0,0), new(0,1,0), new(0,-1,0), new(0,0,1), new(0,0,-1) };
    Vector4[] c = { new(0.9f,0.3f,0.2f,1), new(0.9f,0.3f,0.2f,1), new(0.4f,0.8f,0.3f,1), new(0.4f,0.8f,0.3f,1), new(0.3f,0.5f,0.9f,1), new(0.3f,0.5f,0.9f,1) };
    for (int f = 0; f < 6; f++)
    {
        Vector3 N = n[f], U = MathF.Abs(N.Y) > 0.5f ? new Vector3(1, 0, 0) : new Vector3(0, 1, 0), R = Vector3.Cross(U, N);
        // Left-handed: R = up x normal gives a right vector so (R,U) seen from outside is clockwise in the order below.
        Vector3[] p = { N - R - U, N - R + U, N + R + U, N + R - U };
        for (int k = 0; k < 4; k++)
            verts[f * 4 + k] = new MeshVertex { Px = p[k].X * 0.5f, Py = p[k].Y * 0.5f, Pz = p[k].Z * 0.5f, Nx = N.X, Ny = N.Y, Nz = N.Z, R = c[f].X, G = c[f].Y, B = c[f].Z, A = 1 };
        ushort b = (ushort)(f * 4);
        new ushort[] { b, (ushort)(b + 1), (ushort)(b + 2), b, (ushort)(b + 2), (ushort)(b + 3) }.CopyTo(idx, f * 6);
    }
    using var vb = new GpuBuffer(dev, SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_VERTEX, verts.Length * MeshVertex.Size);
    vb.Upload<MeshVertex>(verts);
    using var ib = new GpuBuffer(dev, SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_INDEX, idx.Length * 2);
    ib.Upload<ushort>(idx);
    var depth = GpuTexture.CreateTarget(dev, dev.Width, dev.Height, GpuDevice.DepthFormat, false);

    int frames = opt.Frames < 0 ? int.MaxValue : opt.Frames;
    bool quit = false;
    for (int frame = 0; frame < frames && !quit; frame++)
    {
        SDL_Event e;
        while (SDL_PollEvent(&e)) if (e.type == (uint)SDL_EventType.SDL_EVENT_QUIT) quit = true;
        var cmd = dev.BeginFrame();
        if (depth.Width != dev.Width || depth.Height != dev.Height) { depth.Dispose(); depth = GpuTexture.CreateTarget(dev, dev.Width, dev.Height, GpuDevice.DepthFormat, false); }
        float t = frame / 60f;
        // Left-handed view/projection (Unity convention), D3D clip depth 0..1.
        var model = Matrix4x4.CreateRotationY(t * 0.8f + 0.6f) * Matrix4x4.CreateRotationX(0.45f);
        var view = Matrix4x4.CreateLookAtLeftHanded(new Vector3(0, 0.6f, -2.6f), Vector3.Zero, Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfViewLeftHanded(MathF.PI / 3, dev.Width / (float)dev.Height, 0.1f, 100f);
        var mvp = model * view * proj; // System.Numerics is row-vector; HLSL mul(M, v) with column-major upload of M^T... upload transposed
        var ub = stackalloc Matrix4x4[2];
        ub[0] = Matrix4x4.Transpose(mvp); ub[1] = Matrix4x4.Transpose(model);
        // HLSL default is column-major packing: memory column k = HLSL column k. mul(M,v) uses M rows = our transposed rows. Uploading M^T row-major == M column-major.
        ub[0] = mvp; ub[1] = model;
        var color = new SDL_GPUColorTargetInfo { texture = dev.Backbuffer.Handle, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE, clear_color = new SDL_FColor { r = 0.45f, g = 0.62f, b = 0.82f, a = 1 } };
        var ds = new SDL_GPUDepthStencilTargetInfo { texture = depth.Handle, clear_depth = 1, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_DONT_CARE };
        var pass = SDL_BeginGPURenderPass(cmd, &color, 1, &ds);
        SDL_BindGPUGraphicsPipeline(pass, pipe.Handle);
        var vbb = new SDL_GPUBufferBinding { buffer = vb.Handle };
        SDL_BindGPUVertexBuffers(pass, 0, &vbb, 1);
        var ibb = new SDL_GPUBufferBinding { buffer = ib.Handle };
        SDL_BindGPUIndexBuffer(pass, &ibb, SDL_GPUIndexElementSize.SDL_GPU_INDEXELEMENTSIZE_16BIT);
        SDL_PushGPUVertexUniformData(cmd, 0, (IntPtr)ub, (uint)(2 * sizeof(Matrix4x4)));
        SDL_DrawGPUIndexedPrimitives(pass, 36, 1, 0, 0, 0);
        SDL_EndGPURenderPass(pass);
        string shot = null;
        for (int s = 0; s < opt.Shots.Count; s++) if (opt.ShotFrame(s) == frame) shot = opt.Shots[s].path;
        dev.EndFrame(shot);
    }
    depth.Dispose();
}
