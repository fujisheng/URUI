Shader "URUI.Effect/Stroke"
{
 Properties {
  [HideInInspector] _UruiParameters("Parameters",2D)="black" {}
 }
 SubShader { Cull Off ZWrite Off ZTest Always Blend One OneMinusSrcAlpha
  Pass { CGPROGRAM
   #pragma target 3.5
   #pragma vertex vert
   #pragma fragment frag
   #include "UnityCG.cginc"
   #include "Packages/com.fujisheng.urui/Runtime/Resources/URUI/RenderParameters.cginc"
   struct input { float4 vertex:POSITION; float4 color:COLOR; float2 parameter:TEXCOORD1; };
   struct output { float4 vertex:SV_POSITION; float4 color:COLOR; float4 pixel:TEXCOORD0; nointerpolation float4 clipRect:TEXCOORD1; nointerpolation float flags:TEXCOORD2; };
   output vert(input v)
   {
    output o;
    o.pixel=UruiParameterPosition(v.vertex,v.parameter.y);
    o.vertex=mul(UNITY_MATRIX_VP,o.pixel);
    o.clipRect=UruiParameter(v.parameter.y,4);
    o.flags=UruiParameter(v.parameter.y,7).x;
    o.color=float4(v.color.rgb*v.color.a,v.color.a)*UruiParameter(v.parameter.y,5);
    return o;
   }
   float4 frag(output i):SV_Target { UruiParameterClip(i.pixel,i.clipRect,i.flags); return i.color; }
   ENDCG
  }
 }
}
