shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform vec4 water_color : source_color = vec4(0.22, 0.55, 0.68, 0.6);
/// Matches the open-water shader so the coast doesn't read as a different sea.
uniform float wave_strength = 0.3;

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
	// UV.y encodes distance from shore (1 = land side, 0 = water side).
	float shore = UV.y;
	float foam = Foam(shore, world_pos.xz, noise_tex, TIME);
	float waves = Waves(world_pos.xz, noise_tex, TIME);
	waves *= 1.0 - shore;

	// Same wave model as open water, damped towards the beach so the surf lies
	// down where it meets the sand.
	vec3 n = WaveNormal(world_pos.xz, TIME, wave_strength * (1.0 - shore * 0.7), 26.0);
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);
	float cos_theta = clamp(dot(NORMAL, VIEW), 0.0, 1.0);
	float fresnel = 0.02 + 0.98 * pow(1.0 - cos_theta, 5.0);

	vec4 c = clamp(water_color + max(foam, waves), 0.0, 1.0);
	ALBEDO = clamp(c.rgb + fresnel * 0.2, 0.0, 1.0) * visibility;
	// Thin at the waterline, so the beach shows through.
	ALPHA = clamp(c.a * shore + foam * 0.6 + fresnel * 0.25, 0.0, 1.0) * explored;
	SPECULAR = (0.5 + fresnel * 0.5) * explored;
	ROUGHNESS = 0.08;
}
