shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Oceanic shoreline water shader:
//   - Kept identical to open sea shader for seamless mesh boundaries
//   - Less transparent, dense oceanic body (min_absorption = 0.72)
//   - Oceanic palette: vibrant turquoise -> deep abyssal navy

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;

// Kept identical to the open-sea shader: any difference between the two shows
// up as a band along the seam where the two meshes meet.
uniform vec4 shallow_color : source_color = vec4(0.12, 0.52, 0.60, 1.0);
uniform vec4 deep_color : source_color = vec4(0.02, 0.12, 0.28, 1.0);
uniform vec4 foam_color : source_color = vec4(0.96, 0.98, 1.0, 1.0);
uniform vec4 sky_color : source_color = vec4(0.50, 0.66, 0.78, 1.0);

uniform float depth_fade = 0.85;
uniform float wave_strength = 0.45;
uniform float refraction_strength = 0.014;
uniform float foam_distance = 0.45;
uniform float caustic_strength = 0.6;
/// Matches the open sea; see the note there.
uniform float min_absorption : hint_range(0.0, 1.0) = 0.72;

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

float scene_depth_at(vec2 uv, mat4 inv_projection) {
	float raw = texture(depth_texture, uv).r;
	vec4 view = inv_projection * vec4(vec3(uv * 2.0 - 1.0, raw), 1.0);
	return -(view.z / view.w);
}

void fragment() {
	// UV.y is the shore gradient: 1 at the beach, 0 out to sea.
	float shore = UV.y;

	float surface_z = -VERTEX.z;
	float depth_below = max(0.0, scene_depth_at(SCREEN_UV, INV_PROJECTION_MATRIX) - surface_z);

	// Ripples calm down as the water runs up the sand.
	vec3 n = WaveNormal(world_pos.xz, noise_tex, TIME, wave_strength * (1.0 - shore * 0.75));
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	float ref_fade = smoothstep(0.0, 0.5, depth_below) * (1.0 - shore);
	vec2 refract_uv = SCREEN_UV + n.xz * refraction_strength * ref_fade;
	float refract_depth = scene_depth_at(refract_uv, INV_PROJECTION_MATRIX) - surface_z;
	if (refract_depth <= 0.0) {
		refract_uv = SCREEN_UV;
		refract_depth = depth_below;
	}

	float absorbed = 1.0 - exp(-refract_depth / max(0.01, depth_fade));
	// Thin water at the beach still reads as water, and the surf zone is aerated
	// anyway, so absorption never drops to nothing.
	absorbed = mix(min_absorption, 1.0, max(absorbed, shore * 0.5));

	// Dynamic depth blur: crystal clear at the shoreline, soft underwater diffusion further out.
	float blur_lod = mix(0.2, 2.0, absorbed);
	vec3 seabed = textureLod(screen_texture, refract_uv, blur_lod).rgb;
	seabed += Caustics(world_pos.xz, refract_depth, noise_tex, TIME) * caustic_strength;

	vec3 tint = mix(shallow_color.rgb, deep_color.rgb, absorbed);
	vec3 body = mix(seabed * tint, tint, absorbed);

	// Subsurface scattering
	vec3 light_dir = vec3(0.3, 0.8, 0.4);
	float sss_factor = max(0.0, dot(VIEW, -(NORMAL + light_dir * 0.4)));
	float sss = pow(sss_factor, 3.0) * (1.0 - absorbed * 0.6);
	body += shallow_color.rgb * 0.22 * sss;

	float fresnel = 0.02 + 0.98 * pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 5.0);
	vec3 surface = mix(body, sky_color.rgb, fresnel * 0.65);

	// Surf: the beach gradient does most of the work here, with the depth
	// contact band catching rocks that break the surface further out.
	float surf = Foam(shore, world_pos.xz, noise_tex, TIME);
	float contact = DepthIntersectionFoam(
		depth_below, world_pos.xz, noise_tex, TIME, foam_distance);
	float foam = clamp(max(surf, contact), 0.0, 1.0);
	surface = mix(surface, foam_color.rgb, foam);

	ALBEDO = clamp(surface, 0.0, 1.0) * visibility;
	ALPHA = explored;
	SPECULAR = mix(mix(0.4, 1.0, fresnel), 0.1, foam) * explored;
	ROUGHNESS = mix(mix(0.03, 0.12, absorbed), 0.65, foam);
}
