shader_type spatial;
render_mode diffuse_burley, specular_schlick_ggx;

// Blends up to three terrain textures per triangle. Vertex COLOR is the splat
// map (barycentric weights); the three terrain-type indices are carried in
// UV.xy + UV2.x. World XZ position gives stable UVs regardless of elevation.

uniform sampler2DArray terrain_textures : source_color, filter_linear_mipmap, repeat_enable;
uniform sampler2D grid_tex : source_color, filter_linear_mipmap, repeat_enable;
uniform bool show_grid = false;

varying vec3 world_pos;
varying vec3 terrain_idx;

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	terrain_idx = vec3(UV.x, UV.y, UV2.x);
}

void fragment() {
	vec2 uv = world_pos.xz * 0.02;
	vec3 c =
		texture(terrain_textures, vec3(uv, terrain_idx.x)).rgb * COLOR.r +
		texture(terrain_textures, vec3(uv, terrain_idx.y)).rgb * COLOR.g +
		texture(terrain_textures, vec3(uv, terrain_idx.z)).rgb * COLOR.b;
		
	vec3 grid = vec3(1.0);
	if (show_grid) {
		vec2 grid_uv = world_pos.xz;
		grid_uv.x *= 1.0 / (4.0 * 8.66025404);
		grid_uv.y *= 1.0 / (2.0 * 15.0);
		grid = texture(grid_tex, grid_uv).rgb;
	}
	
	ALBEDO = c * grid;
	ROUGHNESS = 0.9;
}
