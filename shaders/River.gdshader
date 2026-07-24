shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Flowing river water, sharing the River() helper with estuaries so their flow
// matches. Drawn after the water surface (render_priority via material).

#include "res://shaders/Water.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform vec4 water_color : source_color = vec4(0.1, 0.4, 0.9, 0.55);

void fragment() {
	float river = River(UV, noise_tex, TIME);
	vec4 c = clamp(water_color + river, 0.0, 1.0);
	ALBEDO = c.rgb;
	ALPHA = c.a;
	ROUGHNESS = 0.2;
}
