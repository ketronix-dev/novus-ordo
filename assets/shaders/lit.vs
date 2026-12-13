// Vertex stage for "lit" meshes whose material rides in the vertex: features,
// walls, bridges, the map border and units. Albedo arrives in the cell-weights
// slot, roughness in uv.x. Features carry no cell indices, so fog of war is
// recovered from world position via the grid-coordinates texture.
layout(location = 0) in vec3 a_position;
layout(location = 1) in vec3 a_normal;
layout(location = 3) in vec3 a_albedo;
layout(location = 4) in vec2 a_uv;

uniform mat4 u_model;          // placement (identity for chunk meshes)
uniform vec3 u_offset;         // wrap-column shift
uniform float u_buildRise;    // construction stages rise from the ground
uniform int u_fog;             // 0 = always visible (border, units)
uniform sampler2D u_gridCoordinates;

out vec3 v_worldPos;
out vec3 v_normal;
out vec3 v_albedo;
out float v_roughness;
out float v_visibility;
out float v_explored;

void main() {
	vec3 world = (u_model * vec4(a_position, 1.0)).xyz + u_offset;
	world.y += u_buildRise;
	v_worldPos = world;
	v_normal = mat3(u_model) * a_normal;
	v_albedo = a_albedo;
	v_roughness = a_uv.x;
	v_visibility = 1.0;
	v_explored = 1.0;
	if (u_fog != 0) {
		vec2 grid_uv = world.xz;
		grid_uv.x *= 1.0 / (4.0 * 8.66025404);
		grid_uv.y *= 1.0 / (2.0 * 15.0);
		vec2 cell_data_coordinates =
			floor(grid_uv) + textureLod(u_gridCoordinates, grid_uv, 0.0).rg;
		cell_data_coordinates *= 2.0;
		vec4 cell_data = hex_get_cell_data_coord(cell_data_coordinates);
		v_visibility = mix(0.25, 1.0, cell_data.x);
		v_explored = cell_data.y;
	}
	gl_Position = u_viewProj * vec4(world, 1.0);
}
