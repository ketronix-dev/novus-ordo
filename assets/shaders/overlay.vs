// Flat overlays drawn over the finished scene without depth testing: path
// highlights and the hover outline. Also the territory borders, which are
// "wide" lines: when u_widePixels > 0, a_uv is an XZ side direction and the
// vertex moves out along it by a half-width of u_widePixels screen pixels,
// but never less than u_wideMinWorld world units -- so a border stays legible
// from far away and does not balloon up close.
layout(location = 0) in vec3 a_position;
layout(location = 1) in vec4 a_color;
layout(location = 2) in vec2 a_uv;
uniform vec3 u_offset;
uniform float u_widePixels;
uniform float u_wideMinWorld;
uniform vec2 u_screenSize;
out vec4 v_color;
out vec2 v_uv;
void main() {
	v_color = a_color;
	v_uv = a_uv;
	vec3 p = a_position + u_offset;
	if (u_widePixels > 0.0) {
		// World units per pixel at this depth: clip w is the view depth.
		float w = (u_viewProj * vec4(p, 1.0)).w;
		float perPixel = 2.0 * w / (u_proj[1][1] * u_screenSize.y);
		float width = max(u_wideMinWorld, u_widePixels * perPixel);
		p.xz += a_uv * width;
		// Only the centre line was draped on the ground; lift by the width so
		// the widened strip clears the slope it crosses.
		p.y += width;
	}
	gl_Position = u_viewProj * vec4(p, 1.0);
}
