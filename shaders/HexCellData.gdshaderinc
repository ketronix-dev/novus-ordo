// Shared access to the per-cell data texture (terrain type + visibility).
// One pixel per cell, indexed by HexCell.Index. Sampled in the vertex stage,
// so use textureLod (mipmap 0). Point-filtered, non-wrapping, linear (raw) data.

// Repeat horizontally so features sampling by world position read the correct
// cell across a wrapping map's seam; vertically there is nothing to wrap to.
uniform sampler2D hex_cell_data : filter_nearest, repeat_enable;
uniform vec4 hex_cell_data_texel_size; // (1/w, 1/h, w, h)

// While editing the map we want to see everything, so visibility (.x) and
// exploration (.y) are forced on. Godot has no global shader keywords, so this
// is a uniform pushed to every material by HexGridChunk.SetEditMode.
uniform bool hex_map_edit_mode = false;

vec4 hex_filter_cell_data(vec4 data) {
	if (hex_map_edit_mode) {
		data.x = 1.0;
		data.y = 1.0;
	}
	return data;
}

// Fetch one cell's data given the three indices carried in a vertex (CUSTOM0.xyz)
// and which of the three to read. Returns raw RGBA; .a is scaled back to the
// 0-255 terrain-type value, .r is visibility (0 or 1).
vec4 hex_get_cell_data(vec3 cell_indices, int index) {
	float idx = cell_indices[index];
	vec2 uv;
	uv.x = (idx + 0.5) * hex_cell_data_texel_size.x;
	float row = floor(uv.x);
	uv.x -= row;
	uv.y = (row + 0.5) * hex_cell_data_texel_size.y;
	vec4 data = textureLod(hex_cell_data, uv, 0.0);
	data.w *= 255.0;
	return hex_filter_cell_data(data);
}

// Fetch cell data directly from XZ cell grid coordinates (used by features,
// which have no cell indices in their mesh).
vec4 hex_get_cell_data_coord(vec2 cell_data_coordinates) {
	vec2 uv = cell_data_coordinates + 0.5;
	uv.x *= hex_cell_data_texel_size.x;
	uv.y *= hex_cell_data_texel_size.y;
	return hex_filter_cell_data(textureLod(hex_cell_data, uv, 0.0));
}
