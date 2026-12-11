// Render/ShadowBake: draws the map's meshes into a height map seen along the
// sun (or straight down, u_bakeSlope = 0). A point lands where its ray towards
// the sun meets the ground plane; the depth test keeps the highest surface.
layout(location = 0) in vec3 a_position;

uniform vec3 u_offset;     // wrap copy of the chunk
// u_bakeRect, u_bakeSlope and u_bakeY are common.glsl's, which every stage includes.

out float v_height;

void main() {
	vec3 p = a_position + u_offset;
	vec2 g = (p.xz - p.y * u_bakeSlope - u_bakeRect.xy) * u_bakeRect.zw;
	v_height = clamp((p.y - u_bakeY.x) * u_bakeY.y, 0.0, 1.0);
	gl_Position = vec4(g * 2.0 - 1.0, 1.0 - 2.0 * v_height, 1.0);
}
