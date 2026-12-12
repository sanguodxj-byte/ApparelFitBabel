#version 330
in vec4 xyuv;
uniform vec4 placement;
out vec2 uv;
void main() {
    gl_Position = vec4((xyuv.xy - vec2(.5,.625)) * placement.zw + placement.xy,0.,1.);
    uv = vec2(xyuv.z, 1.-xyuv.w);
}
