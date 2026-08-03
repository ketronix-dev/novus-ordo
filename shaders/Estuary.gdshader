shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Realistic estuary shader: blends flowing river water into coastal shore water.

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/WaterSurface.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform vec4 water_color : source_color = vec4(0.18, 0.58, 0.78, 0.65);
uniform vec4 foam_color : source_color = vec4(0.95, 0.98, 1.0, 0.9);

uniform float wave_strength = 0.35;

varying vec3 world_pos;
varying float visibility;
varying float explored;

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;

	vec3 indices = CUSTOM0.xyz;
	vec4 cell0 = hex_get_cell_data(indices, 0);
	vec4 cell1 = hex_get_cell_data(indices, 1);
	visibility = cell0.x * COLOR.r + cell1.x * COLOR.g;
	visibility = mix(0.25, 1.0, visibility);
	explored = cell0.y * COLOR.r + cell1.y * COLOR.g;
}

void fragment() {
	float shore = UV.y;
	float coastal_foam = Foam(shore, world_pos.xz, noise_tex, TIME);
	float waves = Waves(world_pos.xz, noise_tex, TIME) * (1.0 - shore);
	float shoreWater = max(coastal_foam, waves);

	// UV2 carries the river-flow coordinates; UV.x blends shore vs. river.
	float river = River(UV2, noise_tex, TIME);
	float water = mix(shoreWater, river, UV.x);

	vec3 n = OceanSurfaceNormal(world_pos.xz, noise_tex, TIME, wave_strength);
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);
	float fresnel = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 4.0);

	vec4 c = clamp(water_color + water * 0.4, 0.0, 1.0);
	vec3 final_rgb = mix(c.rgb, foam_color.rgb, water * 0.5) + fresnel * 0.2;

	ALBEDO = clamp(final_rgb, 0.0, 1.0) * visibility;
	ALPHA = clamp(c.a + fresnel * 0.25 + water * 0.35, 0.0, 1.0) * explored;
	SPECULAR = (0.5 + fresnel * 0.5) * explored;
	ROUGHNESS = 0.12;
}
