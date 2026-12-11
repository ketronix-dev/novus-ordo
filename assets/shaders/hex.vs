// Vertex stage for every mesh built by HexMesh: terrain, roads, water,
// shores, estuaries and rivers. Fetches the three cells' data here so the
// fragment stages only interpolate.
layout(location = 0) in vec3 a_position;
layout(location = 1) in vec3 a_normal;
layout(location = 2) in vec3 a_cellIndices;
layout(location = 3) in vec3 a_cellWeights;
layout(location = 4) in vec2 a_uv;
layout(location = 5) in vec2 a_uv2;

uniform vec3 u_offset;        // wrap-column shift of this chunk
uniform float u_normalOffset; // roads nudge themselves up off the terrain

out vec3 v_worldPos;
out vec3 v_normal;
out vec3 v_weights;
out vec2 v_uv;
out vec2 v_uv2;
out vec4 v_cell0;
out vec4 v_cell1;
out vec4 v_cell2;
out float v_viewDepth;
out vec4 v_resource; // resource view: the three cells' values, blended by weight

void main() {
	vec3 world = a_position + u_offset;
	v_worldPos = world;
	v_normal = a_normal;
	v_weights = a_cellWeights;
	v_uv = a_uv;
	v_uv2 = a_uv2;
	v_cell0 = hex_get_cell_data(a_cellIndices.x);
	v_cell1 = hex_get_cell_data(a_cellIndices.y);
	v_cell2 = hex_get_cell_data(a_cellIndices.z);
	// Blended here: a triangle's three vertices share their cell indices, so this
	// interpolates exactly like blending per fragment by v_weights.
	v_resource = hex_get_resource(a_cellIndices.x) * a_cellWeights.x
		+ hex_get_resource(a_cellIndices.y) * a_cellWeights.y
		+ hex_get_resource(a_cellIndices.z) * a_cellWeights.z;
	world += a_normal * u_normalOffset;
	v_viewDepth = -(u_view * vec4(world, 1.0)).z;
	gl_Position = u_viewProj * vec4(world, 1.0);
}
