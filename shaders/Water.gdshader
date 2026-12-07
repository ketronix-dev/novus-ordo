shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Transparent oceanic water shader:
//   - Crystal transparent shallow water over sand/rocks (min_absorption = 0.10, depth_fade = 4.5)
//   - Oceanic palette: vibrant coastal turquoise -> deep abyssal navy
//   - Ocean swells & glittering ripples (wave_strength = 0.55)
//   - Crisp, aerated white seafoam

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/WaterSurface.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : filter_linear_mipmap, repeat_enable;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;

uniform vec4 shallow_color : source_color = vec4(0.12, 0.52, 0.60, 1.0);
// Deep water is still dark, but not the near-black (0.0015, 0.013, 0.061) that
// 0.02/0.12/0.28 decodes to in linear space -- with the map's water only ever
// one elevation step deep, that value turned every pond into an ink blot.
uniform vec4 deep_color : source_color = vec4(0.05, 0.22, 0.42, 1.0);
uniform vec4 foam_color : source_color = vec4(0.96, 0.98, 1.0, 1.0);
/// Stands in for the sky the surface reflects.
uniform vec4 sky_color : source_color = vec4(0.50, 0.66, 0.78, 1.0);

/// Water thickness over which the deep colour is reached.
// Calibrated against the actual geometry, not by eye: WaterSurfaceY is
// (waterLevel - 0.5) * ElevationStep and a submerged cell's floor is
// elevation * ElevationStep, so a generated map's water is exactly one step --
// 1.5 world units -- deep everywhere (measured: all 320 water cells). The old
// 2.4 put that thickness at ~57% absorption before min_absorption was even
// added, i.e. a 1.5-unit puddle rendered as open ocean. 4.5 lands it near a
// third, so the seabed reads through and hand-painted deeper water still sinks
// to deep_color.
uniform float depth_fade = 4.5;
/// Surface ripple strength for ocean swells.
uniform float wave_strength = 0.55;
uniform float refraction_strength = 0.018;
/// How thin the water has to get before geometry breaking the surface grows a
/// contact ring. Kept short on purpose: reaching further, it stopped picking out
/// rocks and started tracing the entire waterline, doubling up with the surf
/// band and drawing a hard bright outline around every lake. Must stay equal
/// across sea, shore and estuary -- they meet along shared edges.
uniform float foam_distance = 0.26;
uniform float caustic_strength = 0.5;
/// Floor on absorption (0.10 = transparent shallow water revealing seabed).
uniform float min_absorption : hint_range(0.0, 1.0) = 0.10;

varying vec3 world_pos;
varying float visibility;
varying float explored;

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;

	vec3 indices = CUSTOM0.xyz;
	vec4 cell0 = hex_get_cell_data(indices, 0);
	vec4 cell1 = hex_get_cell_data(indices, 1);
	vec4 cell2 = hex_get_cell_data(indices, 2);
	visibility = cell0.x * COLOR.r + cell1.x * COLOR.g + cell2.x * COLOR.b;
	visibility = mix(0.25, 1.0, visibility);
	explored = cell0.y * COLOR.r + cell1.y * COLOR.g + cell2.y * COLOR.b;
}

void fragment() {
	float surface_z = -VERTEX.z;
	float depth_below = max(
		0.0, SceneDepthAt(depth_texture, SCREEN_UV, INV_PROJECTION_MATRIX) - surface_z);

	vec3 n = OceanSurfaceNormal(world_pos.xz, noise_tex, TIME, wave_strength);
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	// Refract the floor, easing the offset off as the water thins so the
	// distortion can't drag the beach out over the waterline.
	float ref_fade = smoothstep(0.0, 0.6, depth_below);
	vec2 refract_uv = SCREEN_UV + n.xz * refraction_strength * ref_fade;
	float refract_depth =
		SceneDepthAt(depth_texture, refract_uv, INV_PROJECTION_MATRIX) - surface_z;
	if (refract_depth <= 0.0) {
		refract_uv = SCREEN_UV;      // offset landed on dry ground
		refract_depth = depth_below;
	}

	// Beer-Lambert: how much of the floor survives the trip up. Measured down
	// the water column rather than along the view ray -- see WaterThickness.
	float thickness = WaterThickness(
		depth_texture, refract_uv, INV_PROJECTION_MATRIX, INV_VIEW_MATRIX, world_pos.y);
	float absorbed = 1.0 - exp(-thickness / max(0.01, depth_fade));
	absorbed = mix(min_absorption, 1.0, absorbed);

	// Dynamic depth blur: shallow floor is sharp, deep floor diffuses naturally.
	float blur_lod = mix(0.1, 1.8, absorbed);
	vec3 seabed = textureLod(screen_texture, refract_uv, blur_lod).rgb;

	// Sunlight focused on the floor, so it belongs on the seabed term.
	seabed += Caustics(world_pos.xz, refract_depth, noise_tex, TIME) * caustic_strength;

	vec3 body = SeaBody(seabed, shallow_color.rgb, deep_color.rgb, absorbed);

	body += SeaScatter(shallow_color.rgb, NORMAL, VIEW, absorbed);

	float fresnel = SeaFresnel(NORMAL, VIEW);
	vec3 world_view = normalize(INV_VIEW_MATRIX[3].xyz - world_pos);
	vec3 surface = mix(body, SeaSky(sky_color.rgb, n, world_view), fresnel * 0.65);

	// Foam only where geometry breaks the surface, plus a hint on the crests.
	float crest = Waves(world_pos.xz, noise_tex, TIME, surface_z);
	float foam = clamp(
		DepthIntersectionFoam(depth_below, world_pos.xz, noise_tex, TIME, foam_distance)
		+ crest * 0.12,
		0.0, 1.0);
	surface = mix(surface, foam_color.rgb, foam);

	ALBEDO = clamp(surface, 0.0, 1.0) * visibility;
	// Opaque where explored: the floor arrives through the screen sample above,
	// so alpha is free to carry the fog of war alone.
	ALPHA = explored;
	SPECULAR = mix(mix(0.4, 1.0, fresnel), 0.1, foam) * explored;
	ROUGHNESS = mix(mix(0.03, 0.12, absorbed), 0.65, foam);
}
