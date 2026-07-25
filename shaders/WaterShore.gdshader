shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Realistic shoreline water shader:
//   - Coastal UV distance foam (wave surges lapping against beach/rocks)
//   - Depth-intersection edge foam (detects submerged terrain depth)
//   - Screen-space refraction (underwater seabed distortion)
//   - Animated wave normals & horizon Fresnel reflections

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;

uniform vec4 shallow_color : source_color = vec4(0.24, 0.68, 0.78, 0.45);
uniform vec4 deep_color : source_color = vec4(0.05, 0.28, 0.58, 0.85);
uniform vec4 foam_color : source_color = vec4(0.95, 0.98, 1.0, 0.95);

uniform float wave_strength = 0.4;
uniform float refraction_strength = 0.035;
uniform float foam_distance = 1.0;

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

	// 3. Screen-space refraction for underwater seabed
	vec2 refract_offset = n.xz * refraction_strength * clamp(depth_below, 0.0, 1.0);
	vec2 refract_uv = SCREEN_UV + refract_offset;
	float refract_depth_raw = texture(depth_texture, refract_uv).r;
	vec3 refract_ndc = vec3(refract_uv * 2.0 - 1.0, refract_depth_raw);
	vec4 refract_view = INV_PROJECTION_MATRIX * vec4(refract_ndc, 1.0);
	refract_view.xyz /= refract_view.w;
	float refract_depth_below = -refract_view.z - (-VERTEX.z);
	
	if (refract_depth_below < 0.0) {
		refract_uv = SCREEN_UV;
	}
	vec3 underwater_scene = texture(screen_texture, refract_uv).rgb;

	// 4. Combined Coastal UV Foam & Depth-Intersection Shore Foam
	float coastal_foam = Foam(shore, world_pos.xz, noise_tex, TIME);
	float depth_foam = DepthIntersectionFoam(depth_below, world_pos.xz, noise_tex, TIME, foam_distance);
	float waves = Waves(world_pos.xz, noise_tex, TIME) * (1.0 - shore);
	float total_foam = clamp(coastal_foam + depth_foam * 0.7 + waves * 0.3, 0.0, 1.0);

	// 5. Water color & transparency gradient toward the beach
	vec4 water_base = mix(deep_color, shallow_color, shore);
	vec3 water_blend = mix(underwater_scene, water_base.rgb, water_base.a * (1.0 - shore * 0.5));

	// 6. Fresnel reflection
	float fresnel = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 4.0);

	// 7. Final Albedo & Composition
	vec3 final_rgb = mix(water_blend, foam_color.rgb, total_foam * foam_color.a);
	final_rgb += fresnel * 0.25;

	ALBEDO = clamp(final_rgb, 0.0, 1.0) * visibility;
	// Thin alpha near the waterline so beach sand/rock shows through, dense foam along contact
	ALPHA = clamp(water_base.a * (1.0 - shore * 0.6) + total_foam * 0.7 + fresnel * 0.3, 0.0, 1.0) * explored;
	SPECULAR = (0.5 + fresnel * 0.5) * explored;
	ROUGHNESS = 0.06;
}
