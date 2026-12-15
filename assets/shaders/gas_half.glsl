// The primary cloud marched at half resolution (gas_half.frag) and read back at full resolution (gas.frag, tone
// mapping). Inside a cloud the march is most of the frame, and the gas changes slowly from pixel to pixel, so a quarter
// of the rays carry it; at the lowest quality a sixteenth do. A texel of the march target covers a block of two by two
// pixels (four by four at the lowest quality) and is marched along the ray through the block's centre to the farthest of
// their depths. A pixel takes the texels around it, each only where it was marched to this pixel's own depth, weighted as
// a bilinear lookup would weight them; where none was (an edge of something solid, a thin rock), the pixel marches
// itself. Needs frame.glsl and gas.glsl.
#ifndef GAS_HALF_GLSL
#define GAS_HALF_GLSL
// How far apart two depths may be, as a share of the pixel's, for a texel marched to one to stand for the other.
const float GasHalfTolerance=0.01;
const float GasHalfRadius=2.0;
// How many pixels along a side one texel of the march target covers: 2, or 4 at the lowest quality (the target is the
// same image; a quarter marches into its corner). Uniform across the frame.
int gasHalfScale() { return max(int(frame.gasQuality.x+0.5),2); }
// The size of the march target in use for a window of the depth's size.
ivec2 gasHalfSize(sampler2D depths) { int scale=gasHalfScale(); return (textureSize(depths,0)+scale-1)/scale; }
// The view depth texel `texel` is marched to: the farthest of the full-resolution depths it covers, two by two at a
// time. Reverse depth, so the farthest is the smallest value; sky anywhere in the texel makes it the sky.
float gasHalfDepth(sampler2D depths, ivec2 texel) {
    int scale=gasHalfScale();
    vec2 size=vec2(textureSize(depths,0));
    float farthest=1e9;
    for(int y=0;y<scale;y+=2)
        for(int x=0;x<scale;x+=2) {
            vec4 four=textureGather(depths,(vec2(texel*scale+ivec2(x,y))+1.0)/size,0);
            farthest=min(farthest,min(min(four.x,four.y),min(four.z,four.w)));
        }
    return gasViewDepth(farthest);
}
// The ray through the centre of texel `texel`.
vec3 gasHalfRay(sampler2D depths, ivec2 texel) {
    float scale=float(gasHalfScale());
    return gasRay((vec2(texel)*scale+0.5*scale)/vec2(textureSize(depths,0)));
}
// Whether a lightning cloud's bolt lines can reach this pixel or a half-resolution texel next to it: those pixels march
// themselves, as the half-resolution march leaves the lines out. The test is gasBolts' own, widened by two pixels.
bool gasNearBolt(GasData gas, vec3 ray, float pixelAngle) {
    if(gasKindOf(gas)!=2) return false;
    int slot=gasSlotOf(gas), bolts=int(frame.gasKindTime.w+0.5);
    for(int b=0;b<6;b++) {
        if(b>=bolts) break;
        vec4 bounds=frame.gasBoltHeads[3*b];
        if(int(frame.gasBoltHeads[3*b+1].w+0.5)!=slot) continue;
        float toward=max(dot(bounds.xyz,ray),0.0);
        if(length(bounds.xyz-ray*toward)<=bounds.w+8.0*frame.gasBoltShape.x+2.0*pixelAngle*toward) return true;
    }
    return false;
}
// A glint kept by the march of texel `texel` (gasGlintKept), as the second target holds it: where it is on the screen in
// pixels from the texel's centre (xy), its view depth in kilometres (z) and its brightness (w). Half floats keep a few
// pixels' offset to a hundredth of a pixel, which a camera-relative point in metres would not. They end at 65,504, so
// the depth is in kilometres: in metres a glint past 65.5 km, which a huge cloud reaches, was infinitely far.
const float GasGlintDepthUnit=1000.0;
vec4 gasHalfKeepGlint(sampler2D depths, ivec2 texel, vec4 kept) {
    float forward=dot(kept.xyz,frame.cameraForward.xyz);
    vec2 at=vec2(dot(kept.xyz,frame.cameraRight.xyz)/(frame.lens.x*frame.lens.y),-dot(kept.xyz,frame.cameraUp.xyz)/frame.lens.x)/forward;
    vec2 pixel=(at*0.5+0.5)*vec2(textureSize(depths,0));
    return vec4(pixel-(vec2(texel)+0.5)*float(gasHalfScale()),forward/GasGlintDepthUnit,kept.w);
}
// The ice glints around full-resolution pixel `pixel` that the half-resolution march kept, in front of view depth
// `depth`, drawn for this pixel's own ray as the full march would. A glint near a block's edge may be kept by the
// texels on both sides of it: it is drawn once, the brighter.
vec3 gasHalfGlints(sampler2D glints, sampler2D depths, ivec2 pixel, float depth, vec3 ray, float pixelAngle) {
    int scale=gasHalfScale();
    ivec2 size=gasHalfSize(depths), base=pixel/scale;
    vec2 screen=vec2(textureSize(depths,0));
    vec3 found[9];
    float bright[9];
    int count=0;
    for(int k=0;k<9;k++) {
        ivec2 texel=base+ivec2(k%3,k/3)-1;
        if(any(lessThan(texel,ivec2(0))) || any(greaterThanEqual(texel,size))) continue;
        vec4 kept=texelFetch(glints,texel,0);
        kept.z*=GasGlintDepthUnit;
        if(kept.w<=0.0 || kept.z>depth) continue;
        vec3 at=vec3((vec2(texel)+0.5)*float(scale)+kept.xy,kept.z);
        bool same=false;
        for(int j=0;j<9;j++) {
            if(j>=count) break;
            if(distance(found[j].xy,at.xy)<0.25 && abs(found[j].z-at.z)<0.01*at.z) { bright[j]=max(bright[j],kept.w); same=true; }
        }
        if(same) continue;
        found[count]=at; bright[count]=kept.w; count++;
    }
    vec3 light=vec3(0);
    for(int j=0;j<9;j++) {
        if(j>=count) break;
        vec3 toward=gasRay(found[j].xy/screen);
        light+=bright[j]*gasGlintSeen(toward*(found[j].z/dot(toward,frame.cameraForward.xyz)),ray,pixelAngle);
    }
    return light;
}
// Whether a draw can hold ice glints: a cold cloud, or a pair, whose partner is the cold one when the draw is not.
bool gasHasGlints(GasData gas) {
    int kind=gasKindOf(gas);
    return frame.gasCold.x>0.0 && (kind==1 || (kind==0 && gasSlotOf(gas)>=0));
}
// The primary cloud from the camera to view depth `depth` at full-resolution pixel `pixel`, from the half-resolution
// march; false where no texel around the pixel was marched to its depth.
bool gasHalfRead(sampler2D marched, sampler2D depths, ivec2 pixel, float depth, out vec4 volume) {
    // The target is allocated for the half resolution, so its own size is not the march's: a quarter fills a corner.
    ivec2 size=gasHalfSize(depths);
    // The pixel's centre in texels: (pixel + 0.5) / scale - 0.5.
    vec2 at=(vec2(pixel)+0.5)/float(gasHalfScale())-0.5;
    ivec2 base=ivec2(floor(at));
    vec4 sum=vec4(0);
    float weight=0.0;
    for(int k=0;k<16;k++) {
        ivec2 corner=ivec2(k&3,k>>2)-1;
        ivec2 texel=clamp(base+corner,ivec2(0),size-1);
        vec2 off=abs(vec2(base+corner)-at);
        vec2 share=max(1.0-off/GasHalfRadius,0.0);
        float w=share.x*share.y;
        if(w<=0.0) continue;
        float marchedTo=gasHalfDepth(depths,texel);
        bool same=marchedTo>=Far ? depth>=Far : abs(marchedTo-depth)<=GasHalfTolerance*depth;
        if(!same) continue;
        sum+=w*texelFetch(marched,texel,0);
        weight+=w;
    }
    volume=sum/max(weight,1e-6);
    return weight>0.0;
}
#endif
