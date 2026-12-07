in vec3 v_worldPos;
in vec3 v_normal;
in vec3 v_albedo;
in float v_roughness;
in float v_visibility;
in float v_explored;

out vec4 fragColor;

void main() {
	vec3 N = normalize(v_normal);
	if (!gl_FrontFacing) {
		N = -N;
	}
	vec3 albedo = v_albedo * v_visibility * v_explored;
	vec3 color = Shade(albedo, N, v_worldPos, 0.5 * v_explored, v_roughness, v_explored);
	fragColor = vec4(color + u_background * (1.0 - v_explored), 1.0);
}
