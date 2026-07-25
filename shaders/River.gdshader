shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Flowing river water shader with surface flow animation and specular highlights.

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform vec4 water_color : source_color = vec4(0.15, 0.52, 0.85, 0.6);
uniform vec4 foam_color : source_color = vec4(0.92, 0.96, 1.0, 0.85);

varying float visibility;
varying float explored;

void vertex() {
	vec3 indices = CUSTOM0.xyz;
	vec4 cell0 = hex_get_cell_data(indices, 0);
	vec4 cell1 = hex_get_cell_data(indices, 1);
	visibility = cell0.x * COLOR.r + cell1.x * COLOR.g;
	visibility = mix(0.25, 1.0, visibility);
	explored = cell0.y * COLOR.r + cell1.y * COLOR.g;
}

void fragment() {
	float river = River(UV, noise_tex, TIME);
	vec4 c = clamp(water_color + river * 0.35, 0.0, 1.0);
	vec3 final_rgb = mix(c.rgb, foam_color.rgb, river * 0.45);

	ALBEDO = final_rgb * visibility;
	ALPHA = clamp(c.a + river * 0.25, 0.0, 1.0) * explored;
	SPECULAR = 0.6 * explored;
	ROUGHNESS = 0.15;
}
