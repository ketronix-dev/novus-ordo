shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Fully opaque / ultra-turbid water shader:
//   - Fast extinction depth (depth_fade = 0.4) & high base alpha completely hide the seabed/bottom
//   - Rich silty teal murky water tone
//   - Crisp, beautiful white seafoam floating on top

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;

uniform vec4 shallow_color : source_color = vec4(0.14, 0.40, 0.42, 0.96);
uniform vec4 deep_color : source_color = vec4(0.02, 0.12, 0.16, 1.0);
uniform vec4 foam_color : source_color = vec4(0.96, 0.98, 1.0, 0.98);
uniform vec4 sss_color : source_color = vec4(0.12, 0.42, 0.38, 1.0);

/// Distance over which water reaches deep colour absorption (0.4 = completely hides seabed).
uniform float depth_fade = 0.4;
/// Wave normal perturbation strength.
uniform float wave_strength = 0.48;
/// Underwater screen refraction distortion strength.
uniform float refraction_strength = 0.015;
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

	// 2. Animated wave normal
	vec3 n = WaveNormal(world_pos.xz, noise_tex, TIME, wave_strength);
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	// 3. Faded refraction near shallow water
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
	vec3 underwater_scene = max(texture(screen_texture, refract_uv).rgb, shallow_color.rgb * 0.4);

	// 4. Color attenuation via rapid Beer-Lambert absorption for ultra-turbid murky water
	float depth_factor = 1.0 - exp(-depth_below / max(0.01, depth_fade));
	vec4 water_base = mix(shallow_color, deep_color, depth_factor);
	
	// Ultra-opaque water base masks out underwater seabed completely (water_base.a >= 0.96)
	vec3 water_surface_rgb = mix(underwater_scene, water_base.rgb, clamp(water_base.a, 0.96, 1.0));

	// 5. Subsurface Scattering & Wave Crest Glow
	float crest = Waves(world_pos.xz, noise_tex, TIME);
	vec3 sss = sss_color.rgb * crest * 0.35;

	// 6. Smooth Shoreline & Depth-Intersection Foam Blend
	float depth_foam = DepthIntersectionFoam(depth_below, world_pos.xz, noise_tex, TIME, foam_distance);
	float total_foam = clamp(depth_foam + crest * 0.35, 0.0, 1.0);
	float foam_blend = smoothstep(0.02, 0.95, total_foam);

	// 7. Direct smooth gradient transition (foam white -> murky water teal)
	vec3 final_rgb = mix(water_surface_rgb + sss, foam_color.rgb, foam_blend * foam_color.a);
	
	// 8. Fresnel reflection
	float fresnel = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 4.2);
	final_rgb += fresnel * 0.22;

	ALBEDO = clamp(final_rgb, 0.0, 1.0) * visibility;
	ALPHA = clamp(water_base.a + fresnel * 0.2 + foam_blend * 0.4, 0.96, 1.0) * explored;
	SPECULAR = (0.55 + fresnel * 0.45) * explored;
	ROUGHNESS = mix(0.05, 0.22, depth_factor);
}
