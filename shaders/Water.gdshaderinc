// Shared water helpers: dual-layer animated waves, expansive organic shoreline foam,
// depth-intersection foam, caustics, and flowing rivers.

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

// Expansive organic coastal shoreline foam: wide, lush foam coverage with wave surge pulses.
float Foam(float shore, vec2 worldXZ, sampler2D noiseTex, float t) {
	float shoreMask = smoothstep(0.001, 0.99, shore);
	vec2 noiseUV = worldXZ * (2.5 * TILING_SCALE) + vec2(t * 0.035, -t * 0.045);
	vec4 noise = texture(noiseTex, noiseUV);

	// Lapping wave surge pulse moving toward the beach
	float wavePulse = sin(shore * 12.0 - t * 2.2 + noise.r * 3.5) * 0.5 + 0.5;
	wavePulse = smoothstep(0.18, 0.82, wavePulse);

	// Organic cellular foam lace
	float cellularFoam = smoothstep(0.2, 0.7, noise.g * (1.3 - shore * 0.4));
	
	// Wide shore edge accumulation
	float edgeFoam = smoothstep(0.25, 0.98, shore);

	float foamCombine = max(max(cellularFoam * 0.85, edgeFoam * 0.9), wavePulse * 0.65);
	return clamp(foamCombine * shoreMask, 0.0, 1.0);
}

// Large, expansive depth-buffer intersection foam for submerged terrain & coastlines.
float DepthIntersectionFoam(float depthBelow, vec2 worldXZ, sampler2D noiseTex, float t, float foamDist) {
	if (depthBelow <= 0.0 || depthBelow > foamDist) {
		return 0.0;
	}
	float depthFactor = 1.0 - (depthBelow / foamDist);
	vec2 noiseUV = worldXZ * (2.8 * TILING_SCALE) + vec2(t * 0.04, t * 0.025);
	float noiseVal = texture(noiseTex, noiseUV).r;
	
	// Wide contact band & soft seafoam gradient
	float contactBand = smoothstep(0.01, 0.95, depthFactor);
	float cellularLace = smoothstep(0.15, 0.75, noiseVal * 0.7 + depthFactor * 0.6);
	float ring = sin(depthFactor * 10.0 - t * 2.8 + noiseVal * 4.0) * 0.5 + 0.5;
	ring = smoothstep(0.3, 0.85, ring);
	
	float foamStrength = max(contactBand * cellularLace, ring * depthFactor * 0.85);
	return clamp(foamStrength, 0.0, 1.0);
}

// Animated underwater light caustics for shallow water.
float Caustics(vec2 worldXZ, float depthBelow, sampler2D noiseTex, float t) {
	if (depthBelow <= 0.05 || depthBelow > 3.5) {
		return 0.0;
	}
	vec2 uv1 = worldXZ * (2.2 * TILING_SCALE) + vec2(t * 0.04, t * 0.02);
	vec2 uv2 = worldXZ * (2.8 * TILING_SCALE) + vec2(-t * 0.03, t * 0.05);
	float c1 = texture(noiseTex, uv1).r;
	float c2 = texture(noiseTex, uv2).g;
	float caustic = min(c1, c2) * 2.2;
	caustic = pow(caustic, 2.5) * (1.0 - depthBelow / 3.5);
	return clamp(caustic, 0.0, 0.5);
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
