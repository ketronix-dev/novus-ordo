shader_type spatial;
render_mode cull_disabled, diffuse_burley, specular_schlick_ggx;

// Terrain features (buildings/farms/plants/walls) are separate prefab meshes, so
// they carry no cell indices. Instead we recover the cell from the vertex world
// position using the grid-coordinates texture, then read that cell's visibility
// from the shared cell-data texture to apply fog of war.

#include "res://shaders/HexCellData.gdshaderinc"

uniform vec4 albedo_color : source_color = vec4(1.0, 1.0, 1.0, 1.0);
uniform float roughness : hint_range(0.0, 1.0) = 0.9;
uniform sampler2D grid_coordinates : filter_nearest, repeat_enable;
uniform vec3 background_color : source_color = vec3(0.3, 0.3, 0.3);

varying float visibility;
varying float explored;

void vertex() {
	vec3 wpos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;

	vec2 grid_uv = vec2(wpos.x, wpos.z);
	grid_uv.x *= 1.0 / (4.0 * 8.66025404);
	grid_uv.y *= 1.0 / (2.0 * 15.0);

	vec2 cell_data_coordinates =
		floor(grid_uv) + textureLod(grid_coordinates, grid_uv, 0.0).rg;
	cell_data_coordinates *= 2.0;

	vec4 cell_data = hex_get_cell_data_coord(cell_data_coordinates);
	visibility = mix(0.25, 1.0, cell_data.x);
	explored = cell_data.y;
}

void fragment() {
	ALBEDO = albedo_color.rgb * visibility * explored;
	SPECULAR = 0.5 * explored;
	ROUGHNESS = roughness;
	AO = explored;
	AO_LIGHT_AFFECT = 1.0;
	EMISSION = background_color * (1.0 - explored);
}
