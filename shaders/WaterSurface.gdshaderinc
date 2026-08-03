// Continuous ocean surface detail shared by sea, shores, and estuaries.
// A few broad travelling swells give the reflection a readable direction while
// WaveNormal supplies the smaller, noise-driven ripples.

vec3 OceanSurfaceNormal(vec2 worldXZ, sampler2D noiseTex, float t, float strength) {
	vec2 direction_a = normalize(vec2(0.82, 0.57));
	vec2 direction_b = normalize(vec2(-0.38, 0.92));
	float phase_a = dot(worldXZ, direction_a) * 0.34 - t * 0.72;
	float phase_b = dot(worldXZ, direction_b) * 0.21 - t * 0.43;
	vec2 swell_slope = direction_a * cos(phase_a) * 0.18
		+ direction_b * cos(phase_b) * 0.10;

	vec3 ripples = WaveNormal(worldXZ, noiseTex, t, strength);
	return normalize(vec3(ripples.x + swell_slope.x * strength,
		ripples.y, ripples.z + swell_slope.y * strength));
}
