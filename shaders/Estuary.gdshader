shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// River mouth: the patch where a river fans out into coastal water.
//
// The water body here is deliberately identical to WaterShore's -- same palette,
// same absorption, same fresnel. The estuary shares a mesh edge with the shore
// water, and any difference in how the two shade the water itself shows up as a
// band along that seam. What the estuary adds on top is the river: flow streaks
// pushing out from the mouth, and foam where the current meets the surf.
//
// Mesh UVs: UV.y is the shore gradient (1 at the beach, 0 seaward), UV.x blends
// coastal water into river water, and UV2 carries the river's flow coordinates.

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/WaterSurface.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;

// Kept identical to WaterShore; see the note above.
uniform vec4 shallow_color : source_color = vec4(0.16, 0.72, 0.72, 1.0);
uniform vec4 deep_color : source_color = vec4(0.015, 0.14, 0.31, 1.0);
uniform vec4 foam_color : source_color = vec4(0.96, 0.98, 1.0, 1.0);
uniform vec4 sky_color : source_color = vec4(0.62, 0.77, 0.87, 1.0);
/// Silt the river carries out into the bay, mixed in towards the mouth.
uniform vec4 silt_color : source_color = vec4(0.30, 0.45, 0.42, 1.0);

uniform float depth_fade = 1.8;
uniform float wave_strength = 0.28;
uniform float refraction_strength = 0.008;
uniform float foam_distance = 0.24;
uniform float caustic_strength = 0.28;
uniform float min_absorption : hint_range(0.0, 1.0) = 0.03;
/// Facet size in world units. Matched across the water shaders, or the seams
/// between their meshes would catch the light differently.
uniform float facet_size : hint_range(0.2, 8.0) = 1.6;
uniform float facet_relief : hint_range(0.0, 2.0) = 0.72;

varying vec3 world_pos;
varying float visibility;
varying float explored;

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;

	vec3 indices = CUSTOM0.xyz;
	vec4 cell0 = hex_get_cell_data(indices, 0);
	vec4 cell1 = hex_get_cell_data(indices, 1);
	visibility = cell0.x * COLOR.r + cell1.x * COLOR.g;
	visibility = mix(0.25, 1.0, visibility);
	explored = cell0.y * COLOR.r + cell1.y * COLOR.g;
}

void fragment() {
	float shore = UV.y;
	float riverness = UV.x;

	float surface_z = -VERTEX.z;
	float depth_below = max(
		0.0, SceneDepthAt(depth_texture, SCREEN_UV, INV_PROJECTION_MATRIX) - surface_z);

	// Ripples calm down as the water runs up the sand, matching WaterShore.
	float calm = 1.0 - shore * 0.75;
	vec3 n = OceanSurfaceNormal(world_pos.xz, noise_tex, TIME, wave_strength * calm);
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	float ref_fade = smoothstep(0.0, 0.5, depth_below) * (1.0 - shore);
	vec2 refract_uv = SCREEN_UV + n.xz * refraction_strength * ref_fade;
	float refract_depth =
		SceneDepthAt(depth_texture, refract_uv, INV_PROJECTION_MATRIX) - surface_z;
	if (refract_depth <= 0.0) {
		refract_uv = SCREEN_UV;
		refract_depth = depth_below;
	}

	// How much water the light actually travels through, measured straight down
	// rather than along the view ray. Shading from the ray length instead makes
	// the tint deepen whenever the camera tilts toward the horizon, which drags
	// patches of colour across the surface as it moves.
	vec3 bed_world = SceneWorldPosAt(
		depth_texture, refract_uv, INV_PROJECTION_MATRIX, INV_VIEW_MATRIX);
	float thickness = max(0.0, world_pos.y - bed_world.y);

	// Plain depth; see the note in WaterShore on why the shore term was dropped.
	float absorbed = 1.0 - exp(-thickness / max(0.01, depth_fade));
	absorbed = mix(min_absorption, 1.0, absorbed);

	float blur_lod = mix(0.0, 1.0, absorbed);
	vec3 seabed = textureLod(screen_texture, refract_uv, blur_lod).rgb;
	seabed += Caustics(world_pos.xz, refract_depth, noise_tex, TIME) * caustic_strength;

	// Towards the mouth the water carries the river's silt, which is what makes
	// a real estuary read as a distinct plume rather than as plain sea. The silt
	// tints the shallow and deep terms of WaterShore's own body formula instead
	// of rewriting the formula: an earlier version substituted its own blend
	// here, which shaded a touch brighter than the shore water at every depth
	// and drew the estuary as a pale polygon with a crisp edge wherever its
	// mesh ends. With riverness 0 this is WaterShore's body exactly, so the
	// fan's outer edges dissolve against the surrounding water.
	vec3 silted_shallow = mix(shallow_color.rgb, silt_color.rgb, riverness * 0.35);
	vec3 silted_deep = mix(deep_color.rgb, silt_color.rgb, riverness * 0.65);
	vec3 shallow_body = mix(seabed, silted_shallow, 0.82);
	vec3 body = mix(shallow_body, silted_deep, absorbed);

	float fresnel = 0.02 + 0.98 * pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 5.0);
	vec3 surface = mix(body, sky_color.rgb, fresnel * 0.55);

	// Outflow streaks, brightest at the mouth and dying out into the bay.
	float flow = clamp(River(UV2, noise_tex, TIME), 0.0, 1.0);
	surface = mix(surface, surface * 1.15, flow * riverness * 0.5);

	// Surf along the beach, contact foam on anything breaking the surface, and
	// the churn where the outflow shoulders into the incoming waves.
	float surf = Foam(shore, world_pos.xz, noise_tex, TIME);
	float contact = DepthIntersectionFoam(
		depth_below, world_pos.xz, noise_tex, TIME, foam_distance);
	float churn = flow * riverness * 0.7;
	float foam = clamp(max(max(surf, contact), churn), 0.0, 1.0);
	surface = mix(surface, foam_color.rgb, foam);

	ALBEDO = clamp(surface, 0.0, 1.0) * visibility;
	ALPHA = explored;
	SPECULAR = mix(mix(0.5, 1.0, fresnel), 0.1, foam) * explored;
	ROUGHNESS = mix(mix(0.06, 0.16, absorbed), 0.7, foam);
}
