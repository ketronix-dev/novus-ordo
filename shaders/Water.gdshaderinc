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

// --- Surface waves ---------------------------------------------------------
//
// Following the sum-of-sines model from GPU Gems 1, ch.1 (Finch, Cyan Worlds).
// Three things from that chapter matter here:
//
//   * plain sines roll too much; offsetting the sine to be non-negative and
//     raising it to a power sharpens the crests and widens the troughs, which is
//     what real wind waves look like;
//   * the gradient is differentiated analytically rather than sampled with
//     finite differences, so the normal is exact and costs no extra samples;
//   * wave speed follows the deep-water dispersion relation, so long swells move
//     faster than short chop instead of every wave sliding at one rate. That
//     relative motion is what stops the surface looking like a scrolling texture.
//
// Amplitude is kept proportional to wavelength, since surface orientation is
// dominated by the amplitude-to-wavelength ratio, so a constant ratio spends the
// few waves we can afford where they show.

const float WAVE_GRAVITY = 9.81;

// Accumulates one wave's gradient and returns its height.
float HexWave(
	vec2 pos, vec2 dir, float wavelength, float amplitude, float sharpness,
	float t, inout vec2 grad
) {
	float w = TAU / wavelength;
	float speed = sqrt(WAVE_GRAVITY * wavelength / TAU) * w;
	float phase = dot(dir, pos) * w + t * speed;

	// sin folded into 0..1 so the power sharpens crests instead of clipping.
	float s = sin(phase) * 0.5 + 0.5;
	float shaped = pow(s, sharpness);

	// d/dpos of amplitude * s^k  =  amplitude * k * s^(k-1) * 0.5cos(phase) * w * dir
	grad += dir * (amplitude * sharpness * pow(s, sharpness - 1.0) * 0.5 * cos(phase) * w);
	return amplitude * shaped;
}

// Six directional waves spread around the compass, each roughly half the
// wavelength of the last, giving a broad spectrum from swell down to chop.
// `strength` scales the whole gradient: 0 is glass, 1 is choppy.
vec3 WaveNormal(vec2 worldXZ, float t, float strength, float baseWavelength) {
	vec2 grad = vec2(0.0);
	float wavelength = baseWavelength;
	float amplitude = baseWavelength * 0.03; // constant amplitude/length ratio

	// Directions deliberately not evenly spaced, or the sum forms a visible
	// lattice instead of open water.
	// Wavelength ratios are deliberately non-harmonic. Halving each octave, or
	// anything close to it, makes the sum repeat and the surface shows a lattice.
	HexWave(worldXZ, normalize(vec2( 1.00,  0.16)), wavelength, amplitude, 1.6, t, grad);
	wavelength *= 0.73; amplitude *= 0.73;
	HexWave(worldXZ, normalize(vec2( 0.42,  0.91)), wavelength, amplitude, 1.8, t, grad);
	wavelength *= 0.41; amplitude *= 0.41;
	HexWave(worldXZ, normalize(vec2(-0.77,  0.64)), wavelength, amplitude, 2.0, t, grad);
	wavelength *= 0.67; amplitude *= 0.67;
	HexWave(worldXZ, normalize(vec2(-0.31, -0.95)), wavelength, amplitude, 2.2, t, grad);
	wavelength *= 0.38; amplitude *= 0.38;
	HexWave(worldXZ, normalize(vec2( 0.88, -0.47)), wavelength, amplitude, 2.4, t, grad);
	wavelength *= 0.61; amplitude *= 0.61;
	HexWave(worldXZ, normalize(vec2(-0.95, -0.22)), wavelength, amplitude, 2.6, t, grad);

	// A height field's normal is (-dh/dx, 1, -dh/dz).
	return normalize(vec3(-grad.x * strength, 1.0, -grad.y * strength));
}

// Height of the same field, used to find crests for foam.
float WaveCrest(vec2 worldXZ, float t, float baseWavelength) {
	vec2 grad = vec2(0.0);
	float wavelength = baseWavelength;
	float amplitude = 1.0;
	float h = HexWave(worldXZ, normalize(vec2(1.0, 0.16)), wavelength, amplitude, 2.0, t, grad);
	wavelength *= 0.62; amplitude *= 0.62;
	h += HexWave(worldXZ, normalize(vec2(0.42, 0.91)), wavelength, amplitude, 2.4, t, grad);
	wavelength *= 0.58; amplitude *= 0.58;
	h += HexWave(worldXZ, normalize(vec2(-0.77, 0.64)), wavelength, amplitude, 2.8, t, grad);
	return h;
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
