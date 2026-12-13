// Flowing river water.
//
// Built on the same depth/refraction/fresnel model as the sea, because a flat
// tinted quad next to a refracting ocean reads as a painted decal. The
// differences from the sea are the ones a river actually has: it is shallow, so
// the bed shows through and the palette stays green rather than going navy.
//
// Mesh UVs: x runs across the channel (0 and 1 are the banks), y runs
// downstream. Anything that should follow the current keys off those rather
// than off world position, or it slides sideways through every bend.
//
// uv2.x (sea blend): 0 far upstream, 1 at the mouth, baked per vertex from how
// many cells remain before this reach meets standing water, so the river's
// palette eases into the sea's own colours at the coast. uv2.y (mouth fade):
// 0 in the channel, 1 out on open standing water.

// Freshwater palette: a step greener than the sea, at the same brightness.
const vec3 SHALLOW = vec3(0.052, 0.335, 0.265);
const vec3 DEEP = vec3(0.006, 0.093, 0.137);
// The mouth end crossfades every constant to the standing water's
// (water.glsl's StandingWater), or a visible step remains exactly on the
// shared mesh edge.

// A river is a fraction of the sea's depth, so this is correspondingly small.
const float DEPTH_FADE = 0.62;
// A river's bed sits in shadow; letting too much through turns the channel
// into a black slot.
const float MIN_ABSORPTION = 0.22;
const float REFRACTION_STRENGTH = 0.009;
// Small: a river is chopped up, not swelling.
const float WAVE_STRENGTH = 0.22;
const float CAUSTIC_STRENGTH = 0.2;

void main() {
	// Hide the reach under a lake or sea, leaving a small overlap at the mouth.
	if (LakeShore(v_worldPos.xz) < -0.6) {
		discard;
	}
	// Either cell can own the mouth quad. A dry mud channel is still a river.
	bool mud = round(v_cell0.w) == 2.0 || round(v_cell1.w) == 2.0;
	WaterMaterial sea = StandingWater(mud ? v_uv2.y : 0.0);
	vec2 screen_uv = ScreenUV();
	float visibility = mix(0.25, 1.0, v_cell0.x * v_weights.r + v_cell1.x * v_weights.g);
	float explored = v_cell0.y * v_weights.r + v_cell1.y * v_weights.g;

	// Horizontal river faces have an upward normal; waterfall sheets do not.
	float waterfall = 1.0 - abs(normalize(v_normal).y);
	float sea_blend = clamp(v_uv2.x, 0.0, 1.0);
	float mouth_fade = clamp(v_uv2.y, 0.0, 1.0);

	float surface_z = v_viewDepth;
	float depth_below = max(0.0, SceneDepthAt(u_sceneDepth, screen_uv, u_invProj) - surface_z);

	// The UVs repeat once per cell. Whole repeats along y keep the current
	// continuous where one reach ends and the next starts.
	vec2 ripple = texture(u_waveSlopeB, v_uv * vec2(0.25, 2.0) - vec2(0.0, 0.22 * u_time)).ba;
	float detail = 1.0 - smoothstep(65.0, 155.0, surface_z);
	float wave_here = mix(WAVE_STRENGTH, sea.waveStrength, sea_blend);
	vec3 n = normalize(mix(
		vec3(ripple.x * detail, 0.45, ripple.y * detail),
		OceanSurfaceNormal(v_worldPos.xz, u_noise, u_time, wave_here),
		sea_blend));
	vec3 world_view = normalize(u_cameraPos - v_worldPos);

	// Ease the refraction off as the water thins, so the offset can't drag the
	// bank out over the water's edge.
	float ref_fade = smoothstep(0.0, mix(0.2, 0.5, sea_blend), depth_below); // sea end: water.fs
	vec2 refract_uv = screen_uv + n.xz * REFRACTION_STRENGTH * ref_fade;
	float refract_depth = SceneDepthAt(u_sceneDepth, refract_uv, u_invProj) - surface_z;
	if (refract_depth <= 0.0) {
		refract_uv = screen_uv;      // offset landed on the bank
		refract_depth = depth_below;
	}

	// Water the light travels through, measured straight down.
	float thickness;
	vec3 bed = WaterBed(refract_uv, refract_depth, mix(CAUSTIC_STRENGTH, sea.causticStrength, sea_blend), thickness);

	float depth_fade_here = mix(DEPTH_FADE, sea.depthFade, sea_blend);
	float min_absorption_here = mix(MIN_ABSORPTION, sea.minAbsorption, sea_blend);
	float absorbed = 1.0 - exp(-(thickness + sea.shelf * Offshore() * sea_blend) / max(0.01, depth_fade_here));
	absorbed = mix(min_absorption_here, 1.0, absorbed);

	vec3 shallow_here = mix(SHALLOW, sea.shallow, sea_blend);
	vec3 deep_here = mix(DEEP, sea.deep, sea_blend);

	// Keep the sea's per-channel absorption out of inland reaches at sea level.
	vec3 tint = mix(shallow_here, deep_here, absorbed);
	vec3 body_river = mix(bed * WaterTransmittance(tint, absorbed), tint * WaterIncident(), absorbed);
	vec3 body_sea = SeaBody(bed, shallow_here, deep_here, absorbed);
	vec3 body = mix(body_river, body_sea, sea_blend);
	// The estuary and the sea add this too; without it the mouth stays a step darker.
	body += SeaScatter(sea.shallow, n, world_view, absorbed) * sea_blend;

	// A waterfall sees the sky or the sea in the screen copy, not a riverbed;
	// keep the water colour dominant so it cannot turn into a dark wedge.
	float waterfall_mask = smoothstep(0.25, 0.75, waterfall);
	body = mix(body, mix(shallow_here, deep_here, 0.25) * WaterIncident(), waterfall_mask);

	// Weak in the channel: a river is narrower than the SSR hit window, so its
	// reflection picks up the bank or the backdrop and the water reads as a hole.
	float fresnel = SeaFresnel(n, world_view) * mix(0.25, 1.0, sea_blend);
	vec3 surface = mix(body, SeaReflection(n, world_view), fresnel);

	// Flow streaks, scrolling downstream in UV space so they track the bends.
	float flow = clamp(River(vec2(v_uv.x * 5.0, v_uv.y), u_noise, u_time * 0.32), 0.0, 1.0);
	surface *= 1.0 + (flow - 0.35) * 0.42 * detail * (1.0 - sea_blend);

	// Dissolve the overlay into standing water before the last row.
	float to_bank = min(v_uv.x, 1.0 - v_uv.x);
	float side_cut = 1.0 - smoothstep(0.0, 0.46, to_bank);
	float lateral = 1.0 - side_cut * smoothstep(0.0, 0.4, mouth_fade);
	float ragged = mouth_fade * (1.0 + (flow - 0.5) * 0.6);
	float dissolve = (1.0 - smoothstep(0.0, 0.45, ragged)) * lateral;

	fragColor = WaterOutput(
		max(surface, 0.0) * visibility, n,
		mix(0.4, mix(0.9, 1.0, sea_blend), fresnel) * explored,
		mix(mix(0.14, 0.26, absorbed), mix(0.03, 0.12, absorbed), sea_blend),
		explored * dissolve * smoothstep(0.0, 0.18, depth_below));
}
