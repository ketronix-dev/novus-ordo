// Flowing river water.
//
// Built on the same depth/refraction/fresnel model as the sea, because a flat
// tinted quad next to a refracting ocean reads as a painted decal. The
// differences from the sea are the ones a river actually has: it is shallow, so
// the bed shows through and the palette stays green rather than going navy; it
// is narrow and fast, so foam collects along the banks and breaks into
// whitewater instead of forming a surf line.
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
const vec3 SHALLOW = vec3(0.1329, 0.7484, 0.5705);  // sRGB (0.40, 0.88, 0.78)
const vec3 DEEP = vec3(0.0039, 0.1065, 0.1789);     // sRGB (0.05, 0.36, 0.46)
const vec3 FOAM = vec3(0.8900, 0.9551, 1.0);        // sRGB (0.95, 0.98, 1.0)
// The sea's own shading constants; sea_blend crossfades every one of them, or
// a visible step remains exactly on the shared mesh edge. Must match water.fs,
// shore.fs and estuary.fs.
const vec3 SEA_SHALLOW = vec3(0.0134, 0.2330, 0.3185);
const vec3 SEA_DEEP = vec3(0.0039, 0.0397, 0.1473);
const float SEA_MIN_ABSORPTION = 0.10;
const float SEA_DEPTH_FADE = 3.0;
const float SEA_CAUSTIC_STRENGTH = 0.2;
const float SEA_WAVE_STRENGTH = 0.45;

// A river is a fraction of the sea's depth, so this is correspondingly small.
const float DEPTH_FADE = 0.30;
// A river's bed sits in shadow; letting too much through turns the channel
// into a black slot.
const float MIN_ABSORPTION = 0.42;
const float REFRACTION_STRENGTH = 0.009;
// Small: a river is chopped up, not swelling.
const float WAVE_STRENGTH = 0.22;
const float CAUSTIC_STRENGTH = 0.2;
// Width of the foam dragging along each bank, as a share of the channel.
const float BANK_FOAM_WIDTH = 0.20;
const float WHITEWATER = 0.45;
// Smaller, shallower facets than the sea: a channel is only a couple of
// units across.
const float FACET_SIZE = 0.7;
const float FACET_RELIEF = 0.16;

void main() {
	vec2 screen_uv = ScreenUV();
	float visibility = mix(0.25, 1.0, v_cell0.x * v_weights.r + v_cell1.x * v_weights.g);
	float explored = v_cell0.y * v_weights.r + v_cell1.y * v_weights.g;

	// Horizontal river faces have an upward normal; waterfall sheets do not.
	float waterfall = 1.0 - abs(normalize(v_normal).y);
	float sea_blend = clamp(v_uv2.x, 0.0, 1.0);
	float mouth_fade = clamp(v_uv2.y, 0.0, 1.0);

	float surface_z = v_viewDepth;
	float depth_below = max(0.0, SceneDepthAt(u_sceneDepth, screen_uv, u_invProj) - surface_z);

	// The surface converges on the sea's too: faceted normals meeting rolling
	// swells would catch the light differently along the shared edge.
	float wave_here = mix(WAVE_STRENGTH, SEA_WAVE_STRENGTH, sea_blend);
	vec3 n = normalize(mix(
		FacetNormal(v_worldPos.xz, u_noise, u_time, FACET_SIZE, FACET_RELIEF, wave_here, surface_z),
		OceanSurfaceNormal(v_worldPos.xz, u_noise, u_time, wave_here),
		sea_blend));
	vec3 world_view = normalize(u_cameraPos - v_worldPos);

	// Ease the refraction off as the water thins, so the offset can't drag the
	// bank out over the water's edge.
	float ref_fade = smoothstep(0.0, mix(0.2, 0.6, sea_blend), depth_below);
	vec2 refract_uv = screen_uv + n.xz * REFRACTION_STRENGTH * ref_fade;
	float refract_depth = SceneDepthAt(u_sceneDepth, refract_uv, u_invProj) - surface_z;
	if (refract_depth <= 0.0) {
		refract_uv = screen_uv;      // offset landed on the bank
		refract_depth = depth_below;
	}

	// Water the light travels through, measured straight down.
	vec3 bed_world = SceneWorldPosAt(u_sceneDepth, refract_uv, u_invProj, u_invView);
	float thickness = max(0.0, v_worldPos.y - bed_world.y);

	float depth_fade_here = mix(DEPTH_FADE, SEA_DEPTH_FADE, sea_blend);
	float min_absorption_here = mix(MIN_ABSORPTION, SEA_MIN_ABSORPTION, sea_blend);
	float absorbed = 1.0 - exp(-thickness / max(0.01, depth_fade_here));
	absorbed = mix(min_absorption_here, 1.0, absorbed);

	// Barely blurred: you can see the stones in a river.
	float blur_here = mix(mix(0.0, 1.1, absorbed), mix(0.0, 1.0, absorbed), sea_blend);
	vec3 bed = textureLod(u_sceneColor, refract_uv, blur_here).rgb;
	bed += Caustics(v_worldPos.xz, refract_depth, u_noise, u_time)
		* mix(CAUSTIC_STRENGTH, SEA_CAUSTIC_STRENGTH, sea_blend);

	vec3 shallow_here = mix(SHALLOW, SEA_SHALLOW, sea_blend);
	vec3 deep_here = mix(DEEP, SEA_DEEP, sea_blend);

	// Two water models, crossfaded: the river keeps the bed multiplied through
	// its tint, the sea keeps its colour dominant over a faint bed.
	vec3 tint = mix(shallow_here, deep_here, absorbed);
	vec3 body_river = mix(bed * WaterTransmittance(tint, absorbed), tint * WaterIncident(), max(absorbed, 0.78));
	vec3 body_sea = SeaBody(bed, shallow_here, deep_here, absorbed);
	vec3 body = mix(body_river, body_sea, sea_blend);
	// The estuary and the sea add this too; without it the mouth stays a step darker.
	body += SeaScatter(SEA_SHALLOW, n, world_view, absorbed) * sea_blend;

	// A waterfall sees the sky or the sea in the screen copy, not a riverbed;
	// keep the water colour dominant so it cannot turn into a dark wedge.
	float waterfall_mask = smoothstep(0.25, 0.75, waterfall);
	body = mix(body, mix(shallow_here, deep_here, 0.25) * WaterIncident(), waterfall_mask);

	// Weak in the channel: a river is narrower than the SSR hit window, so its
	// reflection picks up the bank or the backdrop and the water reads as a hole.
	float fresnel = SeaFresnel(n, world_view) * mix(0.25, 1.0, sea_blend);
	vec3 surface = mix(body, SeaReflection(n, world_view), fresnel);

	// Flow streaks, scrolling downstream in UV space so they track the bends.
	float flow = clamp(River(v_uv, u_noise, u_time), 0.0, 1.0);
	surface = mix(surface, surface * 1.2, flow * 0.5 * (1.0 - sea_blend));

	// Foam gathers along the banks and the flow crests tear into whitewater.
	// Both die out at the mouth, where the overlay dissolves into standing
	// water along a ragged edge instead of the mesh's straight last row.
	float to_bank = min(v_uv.x, 1.0 - v_uv.x);
	float side_cut = 1.0 - smoothstep(0.0, 0.46, to_bank);
	float lateral = 1.0 - side_cut * smoothstep(0.0, 0.4, mouth_fade);
	float ragged = mouth_fade + (flow - 0.5) * 0.24;
	float dissolve = (1.0 - smoothstep(-0.08, 0.45, ragged)) * lateral;
	float bank = 1.0 - smoothstep(BANK_FOAM_WIDTH * 0.55, BANK_FOAM_WIDTH, to_bank);
	float rapids = smoothstep(1.0 - WHITEWATER * 0.5, 1.0, flow);
	// Bank foam and whitewater are river things: gone before the mouth, or their
	// white lines run on into the sea and mark the seam.
	float foam = clamp(max(bank * (0.35 + flow * 0.65), rapids), 0.0, 1.0) * dissolve
		* (1.0 - smoothstep(0.4, 0.9, sea_blend));
	surface = mix(surface, FoamLit(FOAM, n), foam);

	fragColor = WaterOutput(
		max(surface, 0.0) * visibility, n,
		mix(mix(mix(0.4, 0.9, fresnel), mix(0.4, 1.0, fresnel), sea_blend), 0.1, foam) * explored,
		mix(mix(mix(0.14, 0.26, absorbed), mix(0.03, 0.12, absorbed), sea_blend), 0.65, foam),
		explored * dissolve);
}
