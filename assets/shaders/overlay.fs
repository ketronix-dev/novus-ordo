in vec4 v_color;
in vec2 v_uv;
uniform sampler2D u_texture;
uniform int u_textured;
out vec4 fragColor;
void main() {
	vec4 c = v_color;
	if (u_textured != 0) {
		// The highlight texture is a white ring on black: brightness is coverage.
		c.a *= texture(u_texture, v_uv).r;
	}
	fragColor = c;
}
