// Shared water helpers: animated waves, shore foam, and river flow. Each takes
// the current time `t` explicitly so they work from any shader stage.

// Only the water-family shaders include this file, and none of them include
// HexMetrics directly, so this pulls the tiling constants in exactly once.
#include "res://shaders/HexMetrics.gdshaderinc"

float Waves(vec2 worldXZ, sampler2D noiseTex, float t) {
	vec2 uv1 = worldXZ;
	uv1.y += t;
	vec4 noise1 = texture(noiseTex, uv1 * (3.0 * TILING_SCALE));

	vec2 uv2 = worldXZ;
	uv2.x += t;
	vec4 noise2 = texture(noiseTex, uv2 * (3.0 * TILING_SCALE));

	float blendWave = sin((worldXZ.x + worldXZ.y) * 0.1 + (noise1.y + noise2.z) + t);
	blendWave *= blendWave;

	float waves =
		mix(noise1.z, noise1.w, blendWave) +
		mix(noise2.x, noise2.y, blendWave);
	return smoothstep(0.75, 2.0, waves);
}

float Foam(float shore, vec2 worldXZ, sampler2D noiseTex, float t) {
	shore = sqrt(shore) * 0.9;

	vec2 noiseUV = worldXZ + t * 0.25;
	vec4 noise = texture(noiseTex, noiseUV * (2.0 * TILING_SCALE));

	float distortion1 = noise.x * (1.0 - shore);
	float foam1 = sin((shore + distortion1) * 10.0 - t);
	foam1 *= foam1;

	float distortion2 = noise.y * (1.0 - shore);
	float foam2 = sin((shore + distortion2) * 10.0 + t + 2.0);
	foam2 *= foam2 * 0.7;

	return max(foam1, foam2) * shore;
}

float River(vec2 riverUV, sampler2D noiseTex, float t) {
	vec2 uv = riverUV;
	uv.x = uv.x * 0.0625 + t * 0.005;
	uv.y -= t * 0.25;
	vec4 noise = texture(noiseTex, uv);

	vec2 uv2 = riverUV;
	uv2.x = uv2.x * 0.0625 - t * 0.0052;
	uv2.y -= t * 0.23;
	vec4 noise2 = texture(noiseTex, uv2);

	return noise.x * noise2.w;
}
