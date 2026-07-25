shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Open water. Three things do the heavy lifting for believability:
//   - depth: the sea reads shallow and clear over sand, deep and saturated in a
//     trench, taken from the scene depth behind the surface;
//   - fresnel: water is nearly transparent looking straight down and nearly a
//     mirror at grazing angles, which is what gives it a sense of surface;
//   - rippled normals: without them the specular highlight is a single flat
//     sheet and the surface reads as plastic.

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;

uniform vec4 shallow_color : source_color = vec4(0.28, 0.62, 0.72, 0.55);
uniform vec4 deep_color : source_color = vec4(0.02, 0.14, 0.36, 0.95);

/// Distance over which the water reaches its deep colour.
uniform float depth_fade = 14.0;
/// Ripple strength for the surface normal.
uniform float wave_strength = 0.35;
/// How much the horizon-facing sheen brightens the surface.
uniform float fresnel_strength = 0.6;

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
	// How much water sits between this surface and whatever is behind it.
	float scene_raw = texture(depth_texture, SCREEN_UV).r;
	vec3 ndc = vec3(SCREEN_UV * 2.0 - 1.0, scene_raw);
	vec4 view = INV_PROJECTION_MATRIX * vec4(ndc, 1.0);
	view.xyz /= view.w;
	float depth_below = max(0.0, -view.z - (-VERTEX.z));
	float depth_blend = clamp(depth_below / depth_fade, 0.0, 1.0);

	vec4 base = mix(shallow_color, deep_color, depth_blend);

	// Ripples: perturb the flat surface normal, then light it.
	vec3 n = WaveNormal(world_pos.xz, noise_tex, TIME, wave_strength);
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	float fresnel = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 4.0);

	// Whitecaps where the existing wave field peaks.
	float crest = Waves(world_pos.xz, noise_tex, TIME);

	vec3 albedo = base.rgb + crest * 0.25 + fresnel * fresnel_strength * 0.35;

	ALBEDO = clamp(albedo, 0.0, 1.0) * visibility;
	// Shallow water hides less of the seabed, and a glancing view hides more.
	ALPHA = clamp(base.a + fresnel * 0.35 + crest * 0.2, 0.0, 1.0) * explored;
	SPECULAR = (0.5 + fresnel * 0.5) * explored;
	ROUGHNESS = mix(0.02, 0.16, depth_blend);
}
