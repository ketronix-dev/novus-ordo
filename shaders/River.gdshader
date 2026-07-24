shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Flowing water: two opposing noise samples slide over time to hide the pattern,
// then are added to a base water color for bright highlights and transparency.

uniform sampler2D noise_tex : repeat_enable;
uniform vec4 water_color : source_color = vec4(0.1, 0.4, 0.9, 0.55);

void fragment() {
	float t = TIME;

	vec2 uv1 = UV;
	uv1.x = uv1.x * 0.0625 + t * 0.005;
	uv1.y -= t * 0.25;
	vec4 noise1 = texture(noise_tex, uv1);

	vec2 uv2 = UV;
	uv2.x = uv2.x * 0.0625 - t * 0.0052;
	uv2.y -= t * 0.23;
	vec4 noise2 = texture(noise_tex, uv2);

	vec4 c = clamp(water_color + noise1.r * noise2.a, 0.0, 1.0);
	ALBEDO = c.rgb;
	ALPHA = c.a;
	ROUGHNESS = 0.2;
}
