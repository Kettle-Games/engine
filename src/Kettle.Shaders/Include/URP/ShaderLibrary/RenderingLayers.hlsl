// Kettle's stand-in for URP's RenderingLayers.hlsl. Kettle never writes a rendering-layers
// target, so _WRITE_RENDERING_LAYERS is never defined; the helpers exist for code that names them.
#ifndef KETTLE_URP_RENDERING_LAYERS_INCLUDED
#define KETTLE_URP_RENDERING_LAYERS_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

uint GetMeshRenderingLayer() { return asuint(unity_RenderingLayer.x); }
uint EncodeMeshRenderingLayer() { return GetMeshRenderingLayer(); }
uint EncodeMeshRenderingLayer(uint renderingLayers) { return renderingLayers; }

#endif
