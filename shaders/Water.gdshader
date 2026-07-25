shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Murky / Turbid water shader with rich, beautiful seafoam:
//   - Turbid water absorption: silty greenish-teal shallow water quickly fading into deep murky dark teal
//   - Rapid depth extinction (depth_fade = 3.5) for thick, turbid water weight
//   - Turbid subsurface scattering: sunlight glowing through suspended silt in waves
//   - Screen refraction: hazy underwater seabed distortion
//   - Crisp, beautiful shoreline & depth-intersection foam

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;

uniform vec4 shallow_color : source_color = vec4(0.16, 0.44, 0.45, 0.82);
uniform vec4 deep_color : source_color = vec4(0.03, 0.16, 0.22, 0.98);
uniform vec4 foam_color : source_color = vec4(0.96, 0.98, 1.0, 0.98);
uniform vec4 sss_color : source_color = vec4(0.12, 0.42, 0.38, 1.0);

/// Distance over which water reaches deep colour absorption (lower = murkier).
uniform float depth_fade = 3.5;
/// Wave normal perturbation strength.
uniform float wave_strength = 0.48;
/// Underwater screen refraction distortion strength.
uniform float refraction_strength = 0.05;
/// Distance threshold for depth-intersection foam lines.
uniform float foam_distance = 1.3;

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
	// 1. Calculate depth below water surface using the scene depth buffer
	float scene_raw = texture(depth_texture, SCREEN_UV).r;
	vec3 ndc = vec3(SCREEN_UV * 2.0 - 1.0, scene_raw);
	vec4 view_pos = INV_PROJECTION_MATRIX * vec4(ndc, 1.0);
	view_pos.xyz /= view_pos.w;
	float depth_below = max(0.0, -view_pos.z - (-VERTEX.z));

	// 2. Animated wave normal
	vec3 n = WaveNormal(world_pos.xz, noise_tex, TIME, wave_strength);
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	// 3. Screen-space refraction for turbid underwater distortion
	vec2 refract_offset = n.xz * refraction_strength * clamp(depth_below * 0.5, 0.0, 1.0);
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

	// 4. Color attenuation via Beer-Lambert absorption for murky water
	float depth_factor = 1.0 - exp(-depth_below / max(0.01, depth_fade));
	vec4 water_base = mix(shallow_color, deep_color, depth_factor);
	vec3 water_color_blend = mix(underwater_scene, water_base.rgb, water_base.a);

	// 5. Turbid Subsurface Scattering & Wave Crest Glow
	float crest = Waves(world_pos.xz, noise_tex, TIME);
	vec3 sss = sss_color.rgb * crest * 0.45;

	// 6. Fresnel reflection
	float fresnel = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 4.2);

	// 7. Beautiful Shoreline & Depth-Intersection Foam
	float depth_foam = DepthIntersectionFoam(depth_below, world_pos.xz, noise_tex, TIME, foam_distance);
	float total_foam = clamp(depth_foam + crest * 0.4, 0.0, 1.0);

	// 8. Final Albedo & Composition
	vec3 final_rgb = mix(water_color_blend + sss, foam_color.rgb, total_foam * foam_color.a);
	final_rgb += fresnel * 0.22; // Grazing sheen

	ALBEDO = clamp(final_rgb, 0.0, 1.0) * visibility;
	ALPHA = clamp(water_base.a + fresnel * 0.3 + total_foam * 0.6, 0.0, 1.0) * explored;
	SPECULAR = (0.55 + fresnel * 0.45) * explored;
	ROUGHNESS = mix(0.05, 0.22, depth_factor);
}
