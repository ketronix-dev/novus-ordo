// Shared uniforms and helpers for every hex-map shader. Included by the
// loader in front of each stage's source.

// Texture tiling must be an integer multiple of TILING_SCALE so that
// world-position-based sampling repeats exactly once per chunk. Otherwise
// teleporting a chunk column on a wrapping map would visibly shift its
// texturing, and the east and west map edges would not line up.
// Keep these in sync with HexMetrics.cs.
const float OUTER_TO_INNER = 0.866025404;
const float OUTER_RADIUS = 10.0;
const float CHUNK_SIZE_X = 5.0;
const float TILING_SCALE = 1.0 / (CHUNK_SIZE_X * 2.0 * OUTER_RADIUS / OUTER_TO_INNER);
const float PI = 3.14159265;

uniform mat4 u_view;
uniform mat4 u_proj;
uniform mat4 u_viewProj;
uniform mat4 u_invView;
uniform mat4 u_invProj;
uniform vec3 u_cameraPos;
uniform float u_time;

// Directional light (direction points towards the light), linear colours.
uniform vec3 u_lightDir;
uniform vec3 u_lightColor;
uniform vec3 u_ambient;
// Unexplored cells emit this so they read as empty space, not black terrain.
uniform vec3 u_background;

// Per-cell data texture: one pixel per cell, indexed by HexCell.Index.
// R visibility, G explored, B generator map data, A terrain type / 255.
// Point-filtered, repeating in U so features sampling by world position read
// the correct cell across a wrapping map's seam.
uniform sampler2D u_cellData;
uniform vec4 u_cellDataTexel; // (1/w, 1/h, w, h)
// While editing the map everything is shown: visibility and exploration on.
uniform int u_editMode;

vec4 hex_filter_cell_data(vec4 data) {
	if (u_editMode != 0) {
		data.x = 1.0;
		data.y = 1.0;
	}
	return data;
}

// One cell's data from a cell index. .w comes back as the 0-255 terrain type.
vec4 hex_get_cell_data(float idx) {
	vec2 uv;
	uv.x = (idx + 0.5) * u_cellDataTexel.x;
	float row = floor(uv.x);
	uv.x -= row;
	uv.y = (row + 0.5) * u_cellDataTexel.y;
	vec4 data = textureLod(u_cellData, uv, 0.0);
	data.w *= 255.0;
	return hex_filter_cell_data(data);
}

// Cell data from XZ offset coordinates (features carry no cell indices).
vec4 hex_get_cell_data_coord(vec2 cell_data_coordinates) {
	vec2 uv = cell_data_coordinates + 0.5;
	uv.x *= u_cellDataTexel.x;
	uv.y *= u_cellDataTexel.y;
	return hex_filter_cell_data(textureLod(u_cellData, uv, 0.0));
}

// Physically based shading of one surface point under the sun plus a flat
// ambient term: Burley diffuse, GGX specular with Schlick Fresnel. The light
// colour already carries the factor of PI that cancels the 1/PI of the
// Lambert lobe, so a surface facing the sun shows albedo * light colour.
// `specular` is the 0..1 dielectric specular amount (F0 = 0.16 * s^2); `ao`
// darkens both direct and ambient light.
vec3 Shade(vec3 albedo, vec3 N, vec3 P, float specular, float roughness, float ao) {
	vec3 V = normalize(u_cameraPos - P);
	vec3 L = u_lightDir;
	vec3 H = normalize(L + V);
	float NdotL = max(dot(N, L), 0.0);
	float NdotV = max(dot(N, V), 1e-4);
	float NdotH = max(dot(N, H), 0.0);
	float LdotH = max(dot(L, H), 0.0);

	float fd90m1 = 2.0 * LdotH * LdotH * roughness - 0.5;
	float fdV = 1.0 + fd90m1 * pow(1.0 - NdotV, 5.0);
	float fdL = 1.0 + fd90m1 * pow(1.0 - NdotL, 5.0);
	vec3 diffuse = albedo * (NdotL * fdV * fdL);

	float a = max(roughness * roughness, 0.002);
	float a2 = a * a;
	float d = NdotH * NdotH * (a2 - 1.0) + 1.0;
	float D = a2 / (PI * d * d);
	float k = a * 0.5;
	float vis = 0.25 / ((NdotL * (1.0 - k) + k) * (NdotV * (1.0 - k) + k));
	float f0 = 0.16 * specular * specular;
	float F = f0 + (1.0 - f0) * pow(1.0 - LdotH, 5.0);
	float spec = D * vis * F * NdotL * PI;

	return ((diffuse + vec3(spec)) * u_lightColor + albedo * u_ambient) * ao;
}
