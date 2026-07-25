shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Roads are decals blended over the terrain. The U coordinate goes 1 at the
// road's middle to 0 at its edge; smoothstep gives a solid core with a quick
// fade, and noise makes the edges rugged and the color a bit dirty. Road
// vertices are nudged up along their normal to avoid z-fighting with terrain.

#include "res://shaders/HexCellData.gdshaderinc"
#include "res://shaders/HexMetrics.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform vec4 road_color : source_color = vec4(0.42, 0.3, 0.22, 1.0);

varying vec3 world_pos;
varying float visibility;
varying float explored;

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	VERTEX += NORMAL * 0.06;

	vec3 indices = CUSTOM0.xyz;
	vec4 cell0 = hex_get_cell_data(indices, 0);
	vec4 cell1 = hex_get_cell_data(indices, 1);
	visibility = cell0.x * COLOR.r + cell1.x * COLOR.g;
	visibility = mix(0.25, 1.0, visibility);
	explored = cell0.y * COLOR.r + cell1.y * COLOR.g;
}

void fragment() {
	vec4 noise = texture(noise_tex, world_pos.xz * (3.0 * TILING_SCALE));
	float blend = UV.x;
	blend *= noise.x + 0.5;
	blend = smoothstep(0.4, 0.7, blend);

	vec3 c = road_color.rgb * (noise.y * 0.75 + 0.25) * visibility;
	ALBEDO = c;
	ALPHA = blend * explored;
	SPECULAR = 0.5 * explored;
	ROUGHNESS = 0.9;
}
