shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform vec4 water_color : source_color = vec4(0.1, 0.35, 0.75, 0.65);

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
	float foam = Foam(shore, world_pos.xz, noise_tex, TIME);
	float waves = Waves(world_pos.xz, noise_tex, TIME);
	waves *= 1.0 - shore;
	float shoreWater = max(foam, waves);

	// UV2 carries the river-flow coordinates; UV.x blends shore vs. river.
	float river = River(UV2, noise_tex, TIME);
	float water = mix(shoreWater, river, UV.x);

	vec4 c = clamp(water_color + water, 0.0, 1.0);
	ALBEDO = c.rgb * visibility;
	ALPHA = c.a * explored;
	SPECULAR = 0.5 * explored;
	ROUGHNESS = 0.25;
}
