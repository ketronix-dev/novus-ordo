#version 330
// A rounded box for the 2D UI (Hud), drawn per pixel from its signed distance, so
// it renders the way the mockup's CSS does: anti-aliased edges and corners
// (border-radius), an inside border, a top-to-bottom gradient, and a Gaussian
// box-shadow. Used with raylib's default vertex shader on a quad whose texture
// coordinates run 0..1; Hud.DrawBox sets the uniforms for each box.

in vec2 fragTexCoord;
in vec4 fragColor;
out vec4 finalColor;

uniform vec2 u_size;        // the quad, UI units
uniform vec4 u_box;         // box centre (xy) and half size (zw), from the quad's top left
uniform float u_radius;
uniform vec4 u_top;         // fill, top to bottom of the box (alpha 0: no fill)
uniform vec4 u_bottom;
uniform float u_border;     // border width inside the edge (0: none)
uniform vec4 u_borderColor;
uniform float u_blur;       // > 0: only the box's shadow, with this CSS blur radius, in u_top
uniform float u_shadowY;    // the shadow's vertical offset
uniform float u_px;         // one screen pixel in UI units

float RoundBox(vec2 p, vec2 halfSize, float r) {
	vec2 q = abs(p) - halfSize + r;
	return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

// Abramowitz-Stegun style erf approximation, good to ~1e-3: plenty for 8-bit alpha.
float Erf(float x) {
	float x2 = x * x;
	return sign(x) * sqrt(1.0 - exp(-x2 * (1.27324 + 0.147 * x2) / (1.0 + 0.147 * x2)));
}

void main() {
	vec2 p = fragTexCoord * u_size - u_box.xy;
	float r = min(u_radius, min(u_box.z, u_box.w));
	float d = RoundBox(p, u_box.zw, r);
	float inside = clamp(0.5 - d / u_px, 0.0, 1.0);

	if (u_blur > 0.0) {
		// CSS blurs a box-shadow with a Gaussian of sigma = blur / 2, and paints it
		// only outside the box itself.
		float ds = RoundBox(p - vec2(0.0, u_shadowY), u_box.zw, r);
		float shadow = 0.5 - 0.5 * Erf(ds / (u_blur * 0.5 * 1.41421356));
		finalColor = vec4(u_top.rgb, u_top.a * shadow * (1.0 - inside)) * fragColor;
		return;
	}

	vec4 fill = mix(u_top, u_bottom, clamp((p.y + u_box.w) / (2.0 * u_box.w), 0.0, 1.0));
	float fillA = fill.a * inside;
	float band = u_border > 0.0 ? inside - clamp(0.5 - (d + u_border) / u_px, 0.0, 1.0) : 0.0;
	float borderA = u_borderColor.a * band;
	// Border over fill, then back to straight alpha for raylib's blending.
	float a = borderA + fillA * (1.0 - borderA);
	vec3 rgb = (u_borderColor.rgb * borderA + fill.rgb * fillA * (1.0 - borderA)) / max(a, 1e-5);
	finalColor = vec4(rgb, a) * fragColor;
}
