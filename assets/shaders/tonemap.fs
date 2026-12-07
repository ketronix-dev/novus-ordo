// Filmic tonemap (Uncharted 2 curve with an exposure bias of 2) at exposure
// 0.8 and white point 3, then linear to sRGB for display.
in vec2 v_uv;
uniform sampler2D u_hdr;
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
	vec3 hdr = max(texture(u_hdr, v_uv).rgb, vec3(0.0)) * EXPOSURE;
	fragColor = vec4(LinearToSrgb(Filmic(hdr, WHITE)), 1.0);
}
