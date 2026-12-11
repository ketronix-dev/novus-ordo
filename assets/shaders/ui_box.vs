#version 330
// Hud's rounded boxes: a static unit quad (0..1), placed by u_quad in UI units, so a
// box costs a few uniforms and a draw, never a vertex upload (see Hud.DrawBox).
in vec3 vertexPosition;
uniform mat4 mvp;
uniform vec4 u_p[7]; // the box's parameters, one upload (see ui_box.fs); [0] is the quad: x, y, width, height
#define u_quad u_p[0]
out vec2 fragTexCoord;
out vec4 fragColor;

void main() {
	fragTexCoord = vertexPosition.xy;
	fragColor = vec4(1.0);
	gl_Position = mvp * vec4(u_quad.xy + vertexPosition.xy * u_quad.zw, 0.0, 1.0);
}
