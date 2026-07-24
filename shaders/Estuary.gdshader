shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

#include "res://shaders/Water.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform vec4 water_color : source_color = vec4(0.1, 0.35, 0.75, 0.65);

varying vec3 world_pos;

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
	float shore = UV.y;
	float foam = Foam(shore, world_pos.xz, noise_tex, TIME);
	float waves = Waves(world_pos.xz, noise_tex, TIME);
	waves *= 1.0 - shore;
	float shoreWater = max(foam, waves);

	// UV2 carries the river-flow coordinates; UV.x blends shore vs. river.
	float river = River(UV2, noise_tex, TIME);
	float water = mix(shoreWater, river, UV.x);

	vec4 c = clamp(water_color + water, 0.0, 1.0);
	ALBEDO = c.rgb;
	ALPHA = c.a;
	ROUGHNESS = 0.25;
}
