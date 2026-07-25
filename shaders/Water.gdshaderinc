// Shared water helpers: wave normals, crests, shoreline foam, depth-contact
// foam, caustics and river flow.
//
// Every distance here is in world units, and the sea in this project is only
// about 1.5 units thick. Constants tuned for a metre-scale ocean silently
// degenerate at that size: a foam band wider than the water is deep covers the
// entire sea rather than hugging the coast.

#include "res://shaders/HexMetrics.gdshaderinc"

// Multi-octave height field. Three layers drifting on different headings, so the
// interference keeps moving instead of scrolling as one sheet.
float WaveHeight(vec2 worldXZ, sampler2D noiseTex, float t) {
	vec2 uv1 = worldXZ * (2.5 * TILING_SCALE) + vec2(t * 0.025, t * 0.015);
	vec2 uv2 = worldXZ * (4.3 * TILING_SCALE) + vec2(-t * 0.018, t * 0.032);
	vec2 uv3 = worldXZ * (7.9 * TILING_SCALE) + vec2(t * 0.041, -t * 0.027);
	return texture(noiseTex, uv1).r * 0.55
		+ texture(noiseTex, uv2).g * 0.30
		+ texture(noiseTex, uv3).b * 0.15;
}

// Surface normal by central differences on that field, plus a fine ripple layer
// sampled at a much smaller step. The coarse layer gives the swell its shape;
// the fine one is what catches the light and makes the surface glitter instead
// of looking like tinted glass.
vec3 WaveNormal(vec2 worldXZ, sampler2D noiseTex, float t, float strength) {
	float e = 0.7;
	float hL = WaveHeight(worldXZ - vec2(e, 0.0), noiseTex, t);
	float hR = WaveHeight(worldXZ + vec2(e, 0.0), noiseTex, t);
	float hD = WaveHeight(worldXZ - vec2(0.0, e), noiseTex, t);
	float hU = WaveHeight(worldXZ + vec2(0.0, e), noiseTex, t);
	// Divided by the sample distance so `strength` means the same thing
	// regardless of how far apart the taps are.
	vec2 slope = vec2(hL - hR, hD - hU) / e;

	float f = 0.18;
	vec2 ripple_uv = worldXZ * (13.0 * TILING_SCALE) + vec2(t * 0.06, -t * 0.045);
	float rL = texture(noiseTex, ripple_uv - vec2(f * TILING_SCALE, 0.0)).r;
	float rR = texture(noiseTex, ripple_uv + vec2(f * TILING_SCALE, 0.0)).r;
	float rD = texture(noiseTex, ripple_uv - vec2(0.0, f * TILING_SCALE)).r;
	float rU = texture(noiseTex, ripple_uv + vec2(0.0, f * TILING_SCALE)).r;
	slope += vec2(rL - rR, rD - rU) * 2.5;

	return normalize(vec3(slope.x * strength, 1.0, slope.y * strength));
}

// Crest mask for sparkle and whitecaps. Deliberately noise-only: driving this
// with a world-space sine, as an earlier version did, lays visible diagonal
// stripes across the whole sea.
float Waves(vec2 worldXZ, sampler2D noiseTex, float t) {
	vec2 uv1 = worldXZ * (3.1 * TILING_SCALE) + vec2(t * 0.05, t * 0.07);
	vec2 uv2 = worldXZ * (5.7 * TILING_SCALE) + vec2(-t * 0.06, t * 0.03);
	float crest = texture(noiseTex, uv1).b * 0.6 + texture(noiseTex, uv2).a * 0.4;
	return smoothstep(0.58, 0.86, crest);
}

// Coastal foam, driven by the shore gradient carried in the mesh UVs.
// `shore` is 1 at the beach and 0 out to sea.
float Foam(float shore, vec2 worldXZ, sampler2D noiseTex, float t) {
	vec2 noiseUV = worldXZ * (3.0 * TILING_SCALE) + vec2(t * 0.035, -t * 0.045);
	vec4 noise = texture(noiseTex, noiseUV);

	// Surge running up the beach, its phase broken up by noise so the lines
	// don't read as concentric rings.
	float surge = sin(shore * 9.0 - t * 1.6 + noise.r * 5.0) * 0.5 + 0.5;
	surge = smoothstep(0.45, 0.95, surge);

	// Lace of foam cells, thinning as it leaves the beach.
	float lace = smoothstep(0.45, 0.85, noise.g) * shore;

	// The band starts at the very waterline. Beginning it further up leaves a
	// gap of bright, un-foamed shallow water between the sea and the surf, which
	// reads as a pale ring around every lake.
	float band = smoothstep(0.02, 0.75, shore);

	return clamp(max(band * 0.9, max(surge * band, lace * 0.6)), 0.0, 1.0);
}

// Foam where the water surface meets geometry poking through it. `foamDist` must
// stay well under the water's thickness or this covers the open sea too.
float DepthIntersectionFoam(
	float depthBelow, vec2 worldXZ, sampler2D noiseTex, float t, float foamDist
) {
	if (depthBelow <= 0.0 || depthBelow >= foamDist) {
		return 0.0;
	}
	float contact = 1.0 - depthBelow / foamDist;

	vec2 noiseUV = worldXZ * (3.4 * TILING_SCALE) + vec2(t * 0.04, t * 0.025);
	float noiseVal = texture(noiseTex, noiseUV).r;

	// Soft edge, textured by noise so the contact line stays organic.
	float band = smoothstep(0.05, 0.85, contact);
	return clamp(band * (0.55 + noiseVal * 0.65), 0.0, 1.0);
}

// Light focused by the surface onto the sea floor. Two offset noise samples
// intersected give the characteristic web of bright lines.
float Caustics(vec2 worldXZ, float depthBelow, sampler2D noiseTex, float t) {
	if (depthBelow <= 0.02) {
		return 0.0;
	}
	vec2 uv1 = worldXZ * (3.6 * TILING_SCALE) + vec2(t * 0.035, t * 0.02);
	vec2 uv2 = worldXZ * (4.1 * TILING_SCALE) + vec2(-t * 0.028, t * 0.045);
	float web = min(texture(noiseTex, uv1).r, texture(noiseTex, uv2).g);
	web = pow(clamp(web * 2.3, 0.0, 1.0), 3.0);
	// Brightest just under the surface, fading as the floor drops away.
	return clamp(web * exp(-depthBelow * 0.8), 0.0, 1.0);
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
