shader_type spatial;
render_mode diffuse_burley, specular_schlick_ggx;

// Blends up to three terrain textures per triangle. Vertex COLOR is the splat
// map (barycentric weights). CUSTOM0.xyz carries three cell indices; the actual
// terrain-type index and visibility of each blended cell are read from the
// shared cell-data texture, so editing terrain no longer re-triangulates.
// World XZ position gives stable UVs regardless of elevation.

#include "res://shaders/HexCellData.gdshaderinc"
#include "res://shaders/HexMetrics.gdshaderinc"

uniform sampler2DArray terrain_textures : source_color, filter_linear_mipmap, repeat_enable;
uniform sampler2D grid_tex : source_color, filter_linear_mipmap, repeat_enable;
uniform bool show_grid = false;
// Unexplored cells are made to match the background so they read as unknown
// rather than as black terrain.
uniform vec3 background_color : source_color = vec3(0.3, 0.3, 0.3);
// Debug view: render the generator's per-cell scalar (blue channel) instead of
// terrain textures, to inspect elevation / moisture / climate while tuning.
uniform bool show_map_data = false;

varying vec3 world_pos;
varying vec3 terrain_idx;
varying vec3 visibility;
varying float explored;
varying float map_data;

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;

	vec3 indices = CUSTOM0.xyz;
	vec4 cell0 = hex_get_cell_data(indices, 0);
	vec4 cell1 = hex_get_cell_data(indices, 1);
	vec4 cell2 = hex_get_cell_data(indices, 2);

	terrain_idx = vec3(cell0.w, cell1.w, cell2.w);

	// Visibility 0 = hidden, 1 = visible. Floor hidden cells to 0.25 so the
	// terrain is dim but still readable (fog of war).
	visibility = vec3(cell0.x, cell1.x, cell2.x);
	visibility = mix(vec3(0.25), vec3(1.0), visibility);

	// Exploration blends per-cell like visibility, but as a single factor.
	explored = cell0.y * COLOR.r + cell1.y * COLOR.g + cell2.y * COLOR.b;

	map_data = cell0.z * COLOR.r + cell1.z * COLOR.g + cell2.z * COLOR.b;
}

void fragment() {
	vec2 uv = world_pos.xz * (2.0 * TILING_SCALE);
	vec3 c =
		texture(terrain_textures, vec3(uv, terrain_idx.x)).rgb * COLOR.r * visibility.x +
		texture(terrain_textures, vec3(uv, terrain_idx.y)).rgb * COLOR.g * visibility.y +
		texture(terrain_textures, vec3(uv, terrain_idx.z)).rgb * COLOR.b * visibility.z;

	vec3 grid = vec3(1.0);
	if (show_grid) {
		vec2 grid_uv = world_pos.xz;
		grid_uv.x *= 1.0 / (4.0 * 8.66025404);
		grid_uv.y *= 1.0 / (2.0 * 15.0);
		grid = texture(grid_tex, grid_uv).rgb;
	}

	// Unexplored: no albedo, no specular highlights, no reflections, and emit the
	// background color so the cell is indistinguishable from empty space.
	if (show_map_data) {
		c = vec3(map_data);
	}

	ALBEDO = c * grid * explored;
	SPECULAR = 0.5 * explored;
	ROUGHNESS = 0.9;
	AO = explored;
	AO_LIGHT_AFFECT = 1.0;
	EMISSION = background_color * (1.0 - explored);
}
