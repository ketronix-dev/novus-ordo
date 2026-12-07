shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Oceanic shoreline water shader:
//   - Kept identical to open sea shader for seamless mesh boundaries
//   - Transparent shallow water over beach sand/rocks (min_absorption = 0.10, depth_fade = 4.5)
//   - Oceanic palette: vibrant turquoise -> deep abyssal navy

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/WaterSurface.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

// Kept identical to the open-sea shader: any difference between the two shows
// up as a band along the seam where the two meshes meet.

uniform sampler2D noise_tex : filter_linear_mipmap, repeat_enable;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;
uniform vec4 shallow_color : source_color = vec4(0.12, 0.52, 0.60, 1.0);
uniform vec4 deep_color : source_color = vec4(0.05, 0.22, 0.42, 1.0);
uniform vec4 foam_color : source_color = vec4(0.96, 0.98, 1.0, 1.0);
uniform vec4 sky_color : source_color = vec4(0.50, 0.66, 0.78, 1.0);

uniform float depth_fade = 4.5;
uniform float wave_strength = 0.45;
uniform float refraction_strength = 0.014;
uniform float foam_distance = 0.26;
uniform float caustic_strength = 0.6;
/// Matches the open sea; see the note there.
uniform float min_absorption : hint_range(0.0, 1.0) = 0.10;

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
	// UV.y is the shore gradient: 1 at the beach, 0 out to sea.
	float shore = UV.y;

	float surface_z = -VERTEX.z;
	float depth_below = max(
		0.0, SceneDepthAt(depth_texture, SCREEN_UV, INV_PROJECTION_MATRIX) - surface_z);

	// Ripples calm down as the water runs up the sand.
	vec3 n = OceanSurfaceNormal(world_pos.xz, noise_tex, TIME, wave_strength * (1.0 - shore * 0.75));
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	float ref_fade = smoothstep(0.0, 0.5, depth_below) * (1.0 - shore);
	vec2 refract_uv = SCREEN_UV + n.xz * refraction_strength * ref_fade;
	float refract_depth =
		SceneDepthAt(depth_texture, refract_uv, INV_PROJECTION_MATRIX) - surface_z;
	if (refract_depth <= 0.0) {
		refract_uv = SCREEN_UV;
		refract_depth = depth_below;
	}

	// Plain depth, measured down the water column -- see WaterThickness.
	//
	// This used to force absorption up to at least `shore * 0.5`, which made the
	// water *most* opaque exactly where it is thinnest. That is backwards on its
	// own, and it also broke the estuary seam: a river mouth's fan shares an edge
	// with this mesh at shore values well above zero, and it has no such term, so
	// the two shaded the same water differently right along the join. The pale
	// ring the term was hiding is min_absorption's job.
	float thickness = WaterThickness(
		depth_texture, refract_uv, INV_PROJECTION_MATRIX, INV_VIEW_MATRIX, world_pos.y);
	float absorbed = 1.0 - exp(-thickness / max(0.01, depth_fade));
	absorbed = mix(min_absorption, 1.0, absorbed);

	// Dynamic depth blur: crystal clear at the shoreline, soft underwater diffusion further out.
	float blur_lod = mix(0.1, 1.8, absorbed);
	vec3 seabed = textureLod(screen_texture, refract_uv, blur_lod).rgb;
	seabed += Caustics(world_pos.xz, refract_depth, noise_tex, TIME) * caustic_strength;

	vec3 body = SeaBody(seabed, shallow_color.rgb, deep_color.rgb, absorbed);

	body += SeaScatter(shallow_color.rgb, NORMAL, VIEW, absorbed);

	float fresnel = SeaFresnel(NORMAL, VIEW);
	vec3 world_view = normalize(INV_VIEW_MATRIX[3].xyz - world_pos);
	vec3 surface = mix(body, SeaSky(sky_color.rgb, n, world_view), fresnel * 0.65);

	// Surf: the beach gradient does most of the work here, with the depth
	// contact band catching rocks that break the surface further out.
	// The contact band is held off the beach deliberately. It keys off how thin
	// the water is, so at the waterline itself it saturates -- and the waterline
	// is a geometric intersection between a flat sheet and the ground, so it
	// saturates along a hard line tracing the hex outline exactly. That was the
	// crisp white border still drawn around every coast. Further out, where it
	// exists to catch rocks breaking the surface, it is untouched.
	float surf = Foam(shore, world_pos.xz, noise_tex, TIME);
	float contact = DepthIntersectionFoam(
		depth_below, world_pos.xz, noise_tex, TIME, foam_distance)
		* (1.0 - smoothstep(0.30, 0.75, shore));
	float foam = clamp(max(surf, contact), 0.0, 1.0);
	surface = mix(surface, foam_color.rgb, foam);

	ALBEDO = clamp(surface, 0.0, 1.0) * visibility;
	// Fade the sheet out where the water column actually runs out -- not where
	// the mesh's own gradient says the beach is.
	//
	// This first fed on `shore`, and that was the mistake: `shore` is authored
	// per cell, so anything driven by it steps along hex edges and hands back a
	// polygonal waterline however wide the ramp is made. `thickness` comes from
	// the depth buffer, so it follows the ground under the water and ends where
	// the water really ends. The band is narrow on a steep beach and wide on a
	// shallow one, which is the behaviour that reads as a coastline rather than
	// as an outline.
	float waterline = smoothstep(0.02, 0.40, thickness);
	ALPHA = explored * waterline;
	SPECULAR = mix(mix(0.4, 1.0, fresnel), 0.1, foam) * explored;
	ROUGHNESS = mix(mix(0.03, 0.12, absorbed), 0.65, foam);
}
