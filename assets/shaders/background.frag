#version 450
#include "frame.glsl"

// The far galaxy as it is seen from where the camera is: light gathered along every direction through the galaxy's
// real shape, baked into a cube map on a worker (GalaxySkyBake) and baked again when the camera has moved far enough.
// Two cube maps, so a new bake fades in over the old one; at rest only one is read.
layout(set = 1, binding = 0) uniform samplerCube skyFirst;
layout(set = 1, binding = 1) uniform samplerCube skySecond;

layout(location = 0) in vec2 ndc;
layout(location = 0) out vec4 outColor;

void main()
{
    vec3 dir = normalize(
        frame.cameraForward.xyz
        + frame.cameraRight.xyz * ndc.x * frame.lens.x * frame.lens.y
        - frame.cameraUp.xyz * ndc.y * frame.lens.x);

    vec3 color = vec3(0.0);
    float second = frame.skyBlend.x;
    if (frame.skyBlend.y > 0.0)
    {
        if (second <= 0.0)
            color = texture(skyFirst, dir).rgb;
        else if (second >= 1.0)
            color = texture(skySecond, dir).rgb;
        else
            color = mix(texture(skyFirst, dir).rgb, texture(skySecond, dir).rgb, second);
    }

    // The sector's star: a hard disc with a wide glow.
    float toSun = dot(dir, frame.sunDirection.xyz);
    float disc = smoothstep(0.99985, 0.99994, toSun);
    float glow = pow(max(toSun, 0.0), 1400.0) * 0.9 + pow(max(toSun, 0.0), 90.0) * 0.03;
    color += frame.sunColor.rgb * (disc * 40.0 + glow);

    // The scene's alpha is the jump lens mask (see SceneRenderer); the sky starts it at zero.
    outColor = vec4(color, 0.0);
}
