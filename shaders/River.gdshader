shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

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
// downstream. Anything that should follow the current must key off those rather
// than off world position, or it slides sideways through every bend.

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;

/// Freshwater palette. Sits a step greener than the sea so a river mouth still
/// reads as a different body of water, but at the same brightness -- a muted
/// river next to the turquoise coast just looks like a drainage ditch.
uniform vec4 shallow_color : source_color = vec4(0.40, 0.88, 0.78, 1.0);
uniform vec4 deep_color : source_color = vec4(0.05, 0.36, 0.46, 1.0);
uniform vec4 foam_color : source_color = vec4(0.95, 0.98, 1.0, 1.0);
/// Stands in for the sky the surface reflects.
uniform vec4 sky_color : source_color = vec4(0.50, 0.66, 0.78, 1.0);

/// Sea palette the river blends into as it nears the coast (kept in sync with
/// Water.gdshader's own shallow/deep defaults -- see sea_blend below).
uniform vec4 sea_shallow_color : source_color = vec4(0.16, 0.72, 0.72, 1.0);
uniform vec4 sea_deep_color : source_color = vec4(0.015, 0.14, 0.31, 1.0);
uniform float sea_min_absorption : hint_range(0.0, 1.0) = 0.03;
uniform float sea_depth_fade = 1.8;

/// Water thickness over which the deep colour is reached. A river is a fraction
/// of the sea's depth, so this has to be correspondingly small or the channel
/// comes out uniformly shallow and washed out.
uniform float depth_fade = 0.30;
/// A river is cut into the terrain, so its bed sits in shadow. Letting too much
/// of that through turns the channel into a black slot, so this stays well above
/// the sea's floor even though a river is the shallower of the two.
uniform float min_absorption : hint_range(0.0, 1.0) = 0.42;
uniform float refraction_strength = 0.009;
/// Ripple strength. Small: a river is chopped up, not swelling.
uniform float wave_strength = 0.22;
uniform float caustic_strength = 0.45;
/// Width of the foam dragging along each bank, as a share of the channel.
uniform float bank_foam_width : hint_range(0.0, 0.5) = 0.20;
/// How readily the current breaks into whitewater.
uniform float whitewater : hint_range(0.0, 1.0) = 0.45;
/// Smaller facets than the sea: a channel is only a couple of units across, so
/// sea-sized panes would cut it into two flat halves and nothing more.
uniform float facet_size : hint_range(0.1, 4.0) = 0.7;
/// Shallower chop than the sea, in proportion to the smaller panes.
uniform float facet_relief : hint_range(0.0, 1.0) = 0.16;

varying vec3 world_pos;
varying float visibility;
varying float explored;
varying float waterfall;
/// 0 far upstream, 1 at the mouth. Baked per-vertex by HexGridChunk
/// (RiverSeaBlend) from how many cells remain before this reach meets standing
/// water, so the river's palette eases into the sea's own colours at the coast
/// instead of cutting between them.
varying float sea_blend;
/// 0 in the channel, 1 out on open standing water. The mouth quads reach past
/// the lake's own water edge, so without fading them out there the river mesh
/// visibly stops mid-water on a straight line.
varying float mouth_fade;

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	// Horizontal river faces have an upward normal; waterfall sheets do not.
	waterfall = 1.0 - abs(NORMAL.y);
	sea_blend = clamp(UV2.x, 0.0, 1.0);
	mouth_fade = clamp(UV2.y, 0.0, 1.0);

	vec3 indices = CUSTOM0.xyz;
	vec4 cell0 = hex_get_cell_data(indices, 0);
	vec4 cell1 = hex_get_cell_data(indices, 1);
	visibility = cell0.x * COLOR.r + cell1.x * COLOR.g;
	visibility = mix(0.25, 1.0, visibility);
	explored = cell0.y * COLOR.r + cell1.y * COLOR.g;
}

void fragment() {
	float surface_z = -VERTEX.z;
	float depth_below = max(
		0.0, SceneDepthAt(depth_texture, SCREEN_UV, INV_PROJECTION_MATRIX) - surface_z);

	vec3 n = FacetNormal(
		world_pos.xz, noise_tex, TIME, facet_size, facet_relief, wave_strength, -VERTEX.z);
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	// Ease the refraction off as the water thins, so the offset can't drag the
	// bank out over the water's edge.
	float ref_fade = smoothstep(0.0, 0.2, depth_below);
	vec2 refract_uv = SCREEN_UV + n.xz * refraction_strength * ref_fade;
	float refract_depth =
		SceneDepthAt(depth_texture, refract_uv, INV_PROJECTION_MATRIX) - surface_z;
	if (refract_depth <= 0.0) {
		refract_uv = SCREEN_UV;      // offset landed on the bank
		refract_depth = depth_below;
	}

	// How much water the light actually travels through, measured straight down
	// rather than along the view ray. Shading from the ray length instead makes
	// the tint deepen whenever the camera tilts toward the horizon, which drags
	// patches of colour across the surface as it moves.
	vec3 bed_world = SceneWorldPosAt(
		depth_texture, refract_uv, INV_PROJECTION_MATRIX, INV_VIEW_MATRIX);
	float thickness = max(0.0, world_pos.y - bed_world.y);

	// Ease this reach's own depth_fade/min_absorption toward the sea's, so the
	// water column reads as the sea's before the palette below even applies.
	float depth_fade_here = mix(depth_fade, sea_depth_fade, sea_blend);
	float min_absorption_here = mix(min_absorption, sea_min_absorption, sea_blend);

	// Beer-Lambert: how much of the bed survives the trip up.
	float absorbed = 1.0 - exp(-thickness / max(0.01, depth_fade_here));
	absorbed = mix(min_absorption_here, 1.0, absorbed);

	// Barely blurred: you can see the stones in a river.
	vec3 bed = textureLod(screen_texture, refract_uv, mix(0.0, 1.1, absorbed)).rgb;
	bed += Caustics(world_pos.xz, refract_depth, noise_tex, TIME) * caustic_strength;

	vec3 shallow_here = mix(shallow_color.rgb, sea_shallow_color.rgb, sea_blend);
	vec3 deep_here = mix(deep_color.rgb, sea_deep_color.rgb, sea_blend);
	vec3 tint = mix(shallow_here, deep_here, absorbed);
	// A waterfall sees the sky or the transparent sea in the screen copy, not a
	// riverbed. Keep the water colour dominant so that missing background depth
	// cannot turn its vertical sheet into a dark wedge at the river mouth.
	vec3 body = mix(bed * tint, tint, max(absorbed, 0.78));
	float waterfall_mask = smoothstep(0.25, 0.75, waterfall);
	body = mix(body, mix(shallow_here, deep_here, 0.25), waterfall_mask);

	float fresnel = 0.02 + 0.98 * pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 5.0);
	vec3 surface = mix(body, sky_color.rgb, fresnel * 0.5);

	// Flow streaks, scrolling downstream in UV space so they track the bends.
	float flow = clamp(River(UV, noise_tex, TIME), 0.0, 1.0);
	surface = mix(surface, surface * 1.2, flow * 0.5);

	// Foam gathers where the current rubs the banks, and the crests of the flow
	// noise tear into whitewater. Both die out at the mouth: there are no banks
	// once the channel has opened into a lake, and a foam line running to the
	// mesh's last row of vertices is what makes the cut-off obvious.
	float dissolve = 1.0 - smoothstep(0.0, 0.85, mouth_fade);
	float to_bank = min(UV.x, 1.0 - UV.x);
	float bank = 1.0 - smoothstep(bank_foam_width * 0.55, bank_foam_width, to_bank);
	float rapids = smoothstep(1.0 - whitewater * 0.5, 1.0, flow);
	float foam = clamp(max(bank * (0.35 + flow * 0.65), rapids), 0.0, 1.0) * dissolve;
	surface = mix(surface, foam_color.rgb, foam);

	ALBEDO = clamp(surface, 0.0, 1.0) * visibility;
	// Opaque where explored: the bed arrives through the screen sample above, so
	// alpha is free to carry the fog of war alone -- except at a mouth, where the
	// channel dissolves into the standing water drawn underneath it.
	ALPHA = explored * dissolve;
	SPECULAR = mix(mix(0.4, 0.9, fresnel), 0.1, foam) * explored;
	// Still rougher than the sea. A narrow channel is not wide enough to catch
	// sky across its whole surface, so a mirror finish leaves it dark everywhere
	// the specular lobe misses, with a few blown-out streaks in between.
	ROUGHNESS = mix(mix(0.14, 0.26, absorbed), 0.7, foam);
}
