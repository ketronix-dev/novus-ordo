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
#include "res://shaders/WaterSurface.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : filter_linear_mipmap, repeat_enable;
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

/// The sea's own shading constants. Every one of these has a freshwater
/// counterpart above, and `sea_blend` crossfades between the pair. Blending only
/// the palette is not enough: the two differ in sky tint, fresnel weight,
/// caustics, specular and roughness as well, so a palette-only blend still left
/// a visible colour step exactly on the shared mesh edge.
///
/// A river mouth's quads lie on the estuary fan, which now shades identically to
/// the shore water and the open sea -- one palette over SeaBody, defined in
/// Water.gdshaderinc. These mirror that palette, so they must match
/// Water/WaterShore/Estuary. They previously mirrored an estuary that had since
/// drifted to its own brighter colours, so the channel faded out into a sea
/// colour that no longer existed anywhere on the map.
uniform vec4 sea_shallow_color : source_color = vec4(0.12, 0.52, 0.60, 1.0);
uniform vec4 sea_deep_color : source_color = vec4(0.05, 0.22, 0.42, 1.0);
uniform vec4 sea_sky_color : source_color = vec4(0.50, 0.66, 0.78, 1.0);
uniform float sea_min_absorption : hint_range(0.0, 1.0) = 0.10;
uniform float sea_depth_fade = 4.5;
uniform float sea_caustic_strength = 0.6;
uniform float sea_wave_strength = 0.45;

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

	// The surface itself has to converge too: a channel shaded with faceted
	// normals meeting a sea shaded with rolling swells catches the light
	// differently, and that difference alone traces the shared mesh edge.
	float wave_here = mix(wave_strength, sea_wave_strength, sea_blend);
	vec3 n = normalize(mix(
		FacetNormal(world_pos.xz, noise_tex, TIME, facet_size, facet_relief, wave_here, -VERTEX.z),
		OceanSurfaceNormal(world_pos.xz, noise_tex, TIME, wave_here),
		sea_blend));
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	// Ease the refraction off as the water thins, so the offset can't drag the
	// bank out over the water's edge.
	float ref_fade = smoothstep(0.0, mix(0.2, 0.6, sea_blend), depth_below);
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
	float blur_here = mix(mix(0.0, 1.1, absorbed), mix(0.0, 1.0, absorbed), sea_blend);
	vec3 bed = textureLod(screen_texture, refract_uv, blur_here).rgb;
	bed += Caustics(world_pos.xz, refract_depth, noise_tex, TIME)
		* mix(caustic_strength, sea_caustic_strength, sea_blend);

	vec3 shallow_here = mix(shallow_color.rgb, sea_shallow_color.rgb, sea_blend);
	vec3 deep_here = mix(deep_color.rgb, sea_deep_color.rgb, sea_blend);

	// Two different water models, crossfaded rather than approximated. The river
	// keeps the bed multiplied through its tint (a channel is shallow and its
	// stones read through); the sea keeps its colour dominant over a faint bed
	// (see the note in Water.gdshader). Evaluating both and mixing is what makes
	// the mouth match the sea exactly instead of merely closely.
	vec3 tint = mix(shallow_here, deep_here, absorbed);
	// A waterfall sees the sky or the transparent sea in the screen copy, not a
	// riverbed. Keep the water colour dominant so that missing background depth
	// cannot turn its vertical sheet into a dark wedge at the river mouth.
	vec3 body_river = mix(bed * tint, tint, max(absorbed, 0.78));
	vec3 body_sea = SeaBody(bed, shallow_here, deep_here, absorbed);
	vec3 body = mix(body_river, body_sea, sea_blend);

	float waterfall_mask = smoothstep(0.25, 0.75, waterfall);
	body = mix(body, mix(shallow_here, deep_here, 0.25), waterfall_mask);

	float fresnel = SeaFresnel(NORMAL, VIEW);
	// The sea end of this weight has to be the sea's own 0.65, or the channel
	// keeps reflecting less sky than the water it is dissolving into.
	vec3 world_view = normalize(INV_VIEW_MATRIX[3].xyz - world_pos);
	vec3 sky_here = SeaSky(mix(sky_color.rgb, sea_sky_color.rgb, sea_blend), n, world_view);
	vec3 surface = mix(body, sky_here, fresnel * mix(0.5, 0.65, sea_blend));

	// Flow streaks, scrolling downstream in UV space so they track the bends.
	// They have no counterpart in the sea, so they fade out with everything else.
	float flow = clamp(River(UV, noise_tex, TIME), 0.0, 1.0);
	surface = mix(surface, surface * 1.2, flow * 0.5 * (1.0 - sea_blend));

	// Foam gathers where the current rubs the banks, and the crests of the flow
	// noise tear into whitewater. Both die out at the mouth: there are no banks
	// once the channel has opened into a lake, and a foam line running to the
	// mesh's last row of vertices is what makes the cut-off obvious.
	//
	// The far end is not the overlay's only straight edge, though. Across the
	// mouth the quad lies on top of the estuary and the standing water, and
	// while it is opaque its *sides* cut their surf and silt off along
	// mathematically straight lines. Feather the sides open as the channel
	// crosses into the mouth; upstream they stay crisp, where they sit against
	// land and have to reach it.
	float to_bank = min(UV.x, 1.0 - UV.x);
	float side_cut = 1.0 - smoothstep(0.0, 0.46, to_bank);
	float lateral = 1.0 - side_cut * smoothstep(0.0, 0.4, mouth_fade);

	// Break the fade itself with the flow noise. A dissolve driven by mouth_fade
	// alone still ends on a contour of a mesh coordinate -- smooth, but a curve
	// the eye can follow, so the channel reads as fading out rather than as
	// mixing in. Pushing that contour around with the same noise that draws the
	// current lets the outflow come apart into fingers, which is what a river
	// actually does where it loses its banks. The ramp starts below zero so the
	// overlay is already thinning before the mouth begins, and ends short of one
	// so nothing survives to the mesh's last row of vertices.
	float ragged = mouth_fade + (flow - 0.5) * 0.24;
	float dissolve = (1.0 - smoothstep(-0.08, 0.92, ragged)) * lateral;
	float bank = 1.0 - smoothstep(bank_foam_width * 0.55, bank_foam_width, to_bank);
	float rapids = smoothstep(1.0 - whitewater * 0.5, 1.0, flow);
	float foam = clamp(max(bank * (0.35 + flow * 0.65), rapids), 0.0, 1.0) * dissolve;
	surface = mix(surface, foam_color.rgb, foam);

	ALBEDO = clamp(surface, 0.0, 1.0) * visibility;
	// Opaque where explored: the bed arrives through the screen sample above, so
	// alpha is free to carry the fog of war alone -- except at a mouth, where the
	// channel dissolves into the standing water drawn underneath it.
	ALPHA = explored * dissolve;
	// Specular and roughness converge on the sea's too. A duller, rougher patch
	// of water butted against a sharper one shows the seam under the sun's
	// glitter track even when the albedo already matches.
	SPECULAR = mix(
		mix(mix(0.4, 0.9, fresnel), mix(0.4, 1.0, fresnel), sea_blend), 0.1, foam) * explored;
	// Away from the coast the channel stays rougher than the sea. A narrow
	// channel is not wide enough to catch sky across its whole surface, so a
	// mirror finish leaves it dark everywhere the specular lobe misses, with a
	// few blown-out streaks in between.
	ROUGHNESS = mix(
		mix(mix(0.14, 0.26, absorbed), mix(0.03, 0.12, absorbed), sea_blend), 0.65, foam);
}
