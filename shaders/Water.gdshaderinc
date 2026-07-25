// Shared water helpers: dual-layer animated waves, organic shoreline foam,
// depth-intersection foam, and flowing rivers.

#include "res://shaders/HexMetrics.gdshaderinc"

// Multi-directional height field combining two wave vectors drifting against each other.
float WaveHeight(vec2 worldXZ, sampler2D noiseTex, float t) {
	vec2 uv1 = worldXZ * (2.5 * TILING_SCALE) + vec2(t * 0.025, t * 0.015);
	vec2 uv2 = worldXZ * (4.0 * TILING_SCALE) + vec2(-t * 0.018, t * 0.032);
	vec4 n1 = texture(noiseTex, uv1);
	vec4 n2 = texture(noiseTex, uv2);
	return (n1.r + n2.g * 0.7) * 0.588;
}

// Surface normal derived from wave height field.
vec3 WaveNormal(vec2 worldXZ, sampler2D noiseTex, float t, float strength) {
	float e = 0.8;
	float hL = WaveHeight(worldXZ - vec2(e, 0.0), noiseTex, t);
	float hR = WaveHeight(worldXZ + vec2(e, 0.0), noiseTex, t);
	float hD = WaveHeight(worldXZ - vec2(0.0, e), noiseTex, t);
	float hU = WaveHeight(worldXZ + vec2(0.0, e), noiseTex, t);
	return normalize(vec3((hL - hR) * strength, 1.0, (hD - hU) * strength));
}

// Wave crest peaks for whitecaps and translucency.
float Waves(vec2 worldXZ, sampler2D noiseTex, float t) {
	vec2 uv1 = worldXZ * (1.8 * TILING_SCALE) + vec2(t * 0.08, t * 0.12);
	vec2 uv2 = worldXZ * (2.8 * TILING_SCALE) + vec2(-t * 0.1, t * 0.05);
	float n1 = texture(noiseTex, uv1).b;
	float n2 = texture(noiseTex, uv2).a;
	float wavePulse = sin((worldXZ.x * 0.25 + worldXZ.y * 0.2) + t * 2.0) * 0.5 + 0.5;
	float crest = (n1 * 0.55 + n2 * 0.45) * (0.6 + wavePulse * 0.4);
	return smoothstep(0.42, 0.82, crest);
}

// Organic coastal shoreline foam: smooth continuous transition from beach to water
// with zero dark/black borders.
float Foam(float shore, vec2 worldXZ, sampler2D noiseTex, float t) {
	float shoreMask = smoothstep(0.01, 0.99, shore);
	vec2 noiseUV = worldXZ * (3.0 * TILING_SCALE) + vec2(t * 0.04, -t * 0.05);
	vec4 noise = texture(noiseTex, noiseUV);

	// Lapping wave surge pulse
	float wavePulse = sin(shore * 14.0 - t * 2.5 + noise.r * 3.0) * 0.5 + 0.5;
	wavePulse = smoothstep(0.25, 0.85, wavePulse);

	// Organic cellular foam near the shoreline
	float cellularFoam = smoothstep(0.25, 0.75, noise.g * (1.2 - shore * 0.5));
	
	// Smooth shore edge accumulation
	float edgeFoam = smoothstep(0.5, 0.98, shore);

	float foamCombine = mix(cellularFoam * 0.7, edgeFoam, shore * 0.6) + wavePulse * (1.0 - shore * 0.5) * 0.4;
	return clamp(foamCombine * shoreMask, 0.0, 1.0);
}

// Depth-buffer intersection foam: smooth gradient band around contact boundaries without gaps.
float DepthIntersectionFoam(float depthBelow, vec2 worldXZ, sampler2D noiseTex, float t, float foamDist) {
	if (depthBelow <= 0.0 || depthBelow > foamDist) {
		return 0.0;
	}
	float depthFactor = 1.0 - (depthBelow / foamDist);
	vec2 noiseUV = worldXZ * (3.5 * TILING_SCALE) + vec2(t * 0.05, t * 0.03);
	float noiseVal = texture(noiseTex, noiseUV).r;
	
	float contactBand = smoothstep(0.05, 0.95, depthFactor);
	float foamNoise = smoothstep(0.15, 0.85, noiseVal * depthFactor + 0.25);
	
	return clamp(contactBand * foamNoise, 0.0, 1.0);
}

// River surface flow helper.
float River(vec2 riverUV, sampler2D noiseTex, float t) {
	vec2 uv1 = riverUV;
	uv1.x = uv1.x * 0.0625 + t * 0.005;
	uv1.y -= t * 0.38;
	vec4 noise1 = texture(noiseTex, uv1);

	vec2 uv2 = riverUV;
	uv2.x = uv2.x * 0.0625 - t * 0.0052;
	uv2.y -= t * 0.35;
	vec4 noise2 = texture(noiseTex, uv2);

	return noise1.x * noise2.w * 1.5;
}
