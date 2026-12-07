// Snapshot of the opaque scene for the water: colour into a mipmapped texture
// (refraction with depth blur) and raw depth into a float texture, so the
// water can read both while depth-testing against the live depth buffer.
in vec2 v_uv;
uniform sampler2D u_color;
uniform sampler2D u_depth;
layout(location = 0) out vec4 outColor;
layout(location = 1) out float outDepth;
void main() {
	outColor = texture(u_color, v_uv);
	outDepth = texture(u_depth, v_uv).r;
}
