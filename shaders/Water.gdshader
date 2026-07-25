shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Lighter murky water shader with 10% more transparency & heavy underwater screen blur:
//   - 10% more transparent (shallow_color alpha = 0.85, deep_color alpha = 0.90)
//   - Heavy underwater blur (textureLod LOD 3.5) eliminates sharp terrain step edges & dark reflections
//   - Minimal wave perturbation (wave_strength = 0.04) for a smooth calm surface
//   - Beautiful white seafoam with smooth gradient transition into water

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;

uniform vec4 shallow_color : source_color = vec4(0.38, 0.72, 0.72, 0.85);
uniform vec4 deep_color : source_color = vec4(0.18, 0.48, 0.52, 0.90);
uniform vec4 foam_color : source_color = vec4(0.96, 0.98, 1.0, 0.98);
uniform vec4 sss_color : source_color = vec4(0.32, 0.75, 0.72, 1.0);

/// Distance over which water reaches deep colour absorption.
uniform float depth_fade = 2.0;
/// Wave normal perturbation strength (0.04 = smooth surface, waves barely visible).
uniform float wave_strength = 0.04;
/// Underwater screen refraction distortion strength.
uniform float refraction_strength = 0.01;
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
	// 1. Calculate depth below water surface using scene depth buffer
	float scene_raw = texture(depth_texture, SCREEN_UV).r;
	vec3 ndc = vec3(SCREEN_UV * 2.0 - 1.0, scene_raw);
	vec4 view_pos = INV_PROJECTION_MATRIX * vec4(ndc, 1.0);
	view_pos.xyz /= view_pos.w;
	float depth_below = max(0.0, -view_pos.z - (-VERTEX.z));

	// 2. Animated wave normal (very subtle)
	vec3 n = WaveNormal(world_pos.xz, noise_tex, TIME, wave_strength);
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	// 3. Refraction with faded offset near shallow depth
	float ref_fade = smoothstep(0.1, 0.5, depth_below);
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
	
	// 4. Heavy underwater screen blur (LOD 3.5) dissolves underwater terrain edges & sharp reflections
	vec3 underwater_scene = max(textureLod(screen_texture, refract_uv, 3.5).rgb, shallow_color.rgb * 0.5);

	// 5. Color attenuation via Beer-Lambert absorption
	float depth_factor = 1.0 - exp(-depth_below / max(0.01, depth_fade));
	vec4 water_base = mix(shallow_color, deep_color, depth_factor);
	
	// 10% more transparent water base (water_base.a ~0.85-0.90) softly blends blurred underwater scene
	vec3 water_surface_rgb = mix(underwater_scene, water_base.rgb, water_base.a);

	// 6. Subtle Subsurface Scattering
	float crest = Waves(world_pos.xz, noise_tex, TIME);
	vec3 sss = sss_color.rgb * crest * 0.1;

	// 7. Smooth Shoreline & Depth-Intersection Foam Blend
	float depth_foam = DepthIntersectionFoam(depth_below, world_pos.xz, noise_tex, TIME, foam_distance);
	float total_foam = clamp(depth_foam + crest * 0.08, 0.0, 1.0);
	float foam_blend = smoothstep(0.02, 0.95, total_foam);

	// 8. Direct smooth gradient transition (foam white -> light murky water)
	vec3 final_rgb = mix(water_surface_rgb + sss, foam_color.rgb, foam_blend * foam_color.a);
	
	// 9. Fresnel reflection
	float fresnel = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 4.2);
	final_rgb += fresnel * 0.18;

	ALBEDO = clamp(final_rgb, 0.0, 1.0) * visibility;
	ALPHA = clamp(water_base.a + fresnel * 0.15 + foam_blend * 0.35, 0.85, 0.96) * explored;
	SPECULAR = (0.4 + fresnel * 0.3) * explored;
	ROUGHNESS = mix(0.05, 0.15, depth_factor);
}
