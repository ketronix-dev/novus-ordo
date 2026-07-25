shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Murky shoreline water shader:
//   - Smooth continuous foam transition (zero black lines or dark fringes)
//   - Coastal UV distance foam & depth contact foam
//   - Edge-fade refraction to eliminate dark land sampling artifacts

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;

uniform vec4 shallow_color : source_color = vec4(0.18, 0.44, 0.45, 0.82);
uniform vec4 deep_color : source_color = vec4(0.04, 0.20, 0.28, 0.94);
uniform vec4 foam_color : source_color = vec4(0.96, 0.98, 1.0, 0.98);

uniform float wave_strength = 0.42;
uniform float refraction_strength = 0.035;
uniform float foam_distance = 1.1;

varying vec3 world_pos;
varying float visibility;
varying float explored;

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;

	vec3 indices = CUSTOM0.xyz;
	vec4 cell0 = hex_get_cell_data(indices, 0);
	vec4 cell1 = hex_get_cell_data(indices, 1);
	vec4 cell2 = hex_get_cell_data(indices, 2);
	visibility = cell0.x * COLOR.r + cell1.x * COLOR.g + cell2.x * COLOR.b;
	visibility = mix(0.25, 1.0, visibility);
	explored = cell0.y * COLOR.r + cell1.y * COLOR.g + cell2.y * COLOR.b;
}

void fragment() {
	// UV.y encodes distance from shore (1.0 = land side, 0.0 = water side).
	float shore = UV.y;

	// 1. Scene Depth calculation
	float scene_raw = texture(depth_texture, SCREEN_UV).r;
	vec3 ndc = vec3(SCREEN_UV * 2.0 - 1.0, scene_raw);
	vec4 view_pos = INV_PROJECTION_MATRIX * vec4(ndc, 1.0);
	view_pos.xyz /= view_pos.w;
	float depth_below = max(0.0, -view_pos.z - (-VERTEX.z));

	// 2. Animated wave normal
	vec3 n = WaveNormal(world_pos.xz, noise_tex, TIME, wave_strength);
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	// 3. Refraction with shoreline fade to eliminate dark land sampling black fringes
	float ref_fade = smoothstep(0.08, 0.45, depth_below) * (1.0 - shore * 0.85);
	vec2 refract_offset = n.xz * refraction_strength * ref_fade;
	vec2 refract_uv = SCREEN_UV + refract_offset;
	
	float refract_depth_raw = texture(depth_texture, refract_uv).r;
	vec3 refract_ndc = vec3(refract_uv * 2.0 - 1.0, refract_depth_raw);
	vec4 refract_view = INV_PROJECTION_MATRIX * vec4(refract_ndc, 1.0);
	refract_view.xyz /= refract_view.w;
	float refract_depth_below = -refract_view.z - (-VERTEX.z);
	
	if (refract_depth_below < 0.02) {
		refract_uv = SCREEN_UV;
	}
	vec4 water_base = mix(deep_color, shallow_color, shore);
	vec3 underwater_scene = max(texture(screen_texture, refract_uv).rgb, water_base.rgb * 0.5);

	// 4. Combined Coastal UV Foam & Depth-Intersection Shore Foam
	float coastal_foam = Foam(shore, world_pos.xz, noise_tex, TIME);
	float depth_foam = DepthIntersectionFoam(depth_below, world_pos.xz, noise_tex, TIME, foam_distance);
	float waves = Waves(world_pos.xz, noise_tex, TIME) * (1.0 - shore);
	float total_foam = clamp(coastal_foam + depth_foam * 0.65 + waves * 0.3, 0.0, 1.0);
	float foam_blend = smoothstep(0.02, 0.95, total_foam);

	// 5. Direct smooth color transition (foam white -> murky water color) with ZERO black line
	vec3 water_surface_rgb = mix(underwater_scene, water_base.rgb, water_base.a * (1.0 - shore * 0.5));
	vec3 final_rgb = mix(water_surface_rgb, foam_color.rgb, foam_blend * foam_color.a);

	// 6. Fresnel reflection
	float fresnel = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 3.8);
	final_rgb += fresnel * 0.2;

	ALBEDO = clamp(final_rgb, 0.0, 1.0) * visibility;
	ALPHA = clamp(water_base.a * (1.0 - shore * 0.4) + foam_blend * 0.7 + fresnel * 0.25, 0.0, 1.0) * explored;
	SPECULAR = (0.5 + fresnel * 0.5) * explored;
	ROUGHNESS = 0.1;
}
