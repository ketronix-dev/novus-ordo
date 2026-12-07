// Flat overlays drawn over the finished scene without depth testing: path
// highlights and the hover outline.
layout(location = 0) in vec3 a_position;
layout(location = 1) in vec4 a_color;
layout(location = 2) in vec2 a_uv;
uniform vec3 u_offset;
out vec4 v_color;
out vec2 v_uv;
void main() {
	v_color = a_color;
	v_uv = a_uv;
	gl_Position = u_viewProj * vec4(a_position + u_offset, 1.0);
}
