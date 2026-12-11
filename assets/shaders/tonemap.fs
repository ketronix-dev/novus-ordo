// Filmic tonemap (Uncharted 2 curve with an exposure bias of 2) at exposure
// 0.8 and white point 3, then linear to sRGB for display.
in vec2 v_uv;
uniform sampler2D u_hdr;
uniform sampler2D u_depth;   // the scene's depth buffer
uniform mat4 u_invProjHaze;
uniform vec3 u_hazeColor;    // the background (sky) colour, linear
uniform int u_hazeOn;

// Atmospheric perspective: far ground fades towards the sky's colour, so the
// zoomed-out map gains depth. Nothing within 200 units of the eye (every view
// zoomed in), about half at 450, the top of the zoomed-out view. The colour is the background itself, so
// empty space and unexplored cells, which already show it, don't change.
vec3 Haze(vec3 color) {
	if (u_hazeOn == 0) {
		return color;
	}
	float depth = texture(u_depth, v_uv).r;
	if (depth >= 1.0) {
		return color;
	}
	vec4 view = u_invProjHaze * vec4(v_uv * 2.0 - 1.0, depth * 2.0 - 1.0, 1.0);
	float distance = length(view.xyz / view.w);
	float haze = 1.0 - exp(-max(distance - 200.0, 0.0) * 0.0025);
	return mix(color, u_hazeColor, haze);
}
const float EXPOSURE = 0.8;
const float WHITE = 3.0;
out vec4 fragColor;

vec3 Filmic(vec3 color, float white) {
	const float exposure_bias = 2.0;
	const float A = 0.22 * exposure_bias * exposure_bias;
	const float B = 0.30 * exposure_bias;
	const float C = 0.10;
	const float D = 0.20;
	const float E = 0.01;
	const float F = 0.30;
	vec3 mapped = ((color * (A * color + C * B) + D * E) / (color * (A * color + B) + D * F)) - E / F;
	float white_mapped = ((white * (A * white + C * B) + D * E) / (white * (A * white + B) + D * F)) - E / F;
	return mapped / white_mapped;
}

vec3 LinearToSrgb(vec3 c) {
	c = clamp(c, 0.0, 1.0);
	return mix(c * 12.92, 1.055 * pow(c, vec3(1.0 / 2.4)) - 0.055, step(0.0031308, c));
}

void main() {
	vec3 hdr = Haze(max(texture(u_hdr, v_uv).rgb, vec3(0.0))) * EXPOSURE;
	fragColor = vec4(LinearToSrgb(Filmic(hdr, WHITE)), 1.0);
}
