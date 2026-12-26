// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Floating city: the dome's glass. Slightly dimmed by day, clear at night, see-through from both sides.
Shader "Grimacester/FloatingCityGlass"
{
	Properties
	{
		_MainTex ("Painted beams: colour, alpha = beam", 2D) = "black" {}
		_DayTint ("Glass by day", Color) = (0.10,0.13,0.15,0.30)
		_NightTint ("Glass at night", Color) = (0.02,0.03,0.04,0.05)
		_UseTex ("Has painted beams", Float) = 0
	}
	SubShader
	{
		Tags { "Queue"="Transparent-460" "RenderType"="Transparent" "IgnoreProjector"="True" }
		ZWrite Off Blend One OneMinusSrcAlpha, Zero One
		CGINCLUDE
		#include "FloatingCity.cginc"
		#pragma target 3.0
		sampler2D _MainTex; float4 _MainTex_ST, _DayTint, _NightTint; float _UseTex;
		struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 wp : TEXCOORD1; float3 n : TEXCOORD2; float3 ball : TEXCOORD3; };
		v2f vert (appdata_base v)
		{
			v2f o;
			o.pos = UnityObjectToClipPos(v.vertex); o.wp = mul(unity_ObjectToWorld, v.vertex).xyz;
			o.uv = TRANSFORM_TEX(v.texcoord, _MainTex); o.n = UnityObjectToWorldNormal(v.normal);
			o.ball = UnityObjectToWorldNormal(v.vertex.xyz);   // the round bubble, for one soft glint instead of single flashing panes
			return o;
		}
		float4 Pane (v2f i, float side)
		{
			float clear = ClearOfClouds(i.wp);
			float3 n = normalize(normalize(i.ball) + 0.12 * normalize(i.n)) * side, sun = normalize(SystemCenterPosition.xyz - i.wp), eye = normalize(_WorldSpaceCameraPos - i.wp);
			float day = Daylight(i.wp), rim = pow(1 - saturate(abs(dot(n, eye))), 4);
			float4 g = lerp(_NightTint, _DayTint, day);
			g.a *= side > 0 ? 1 : 0.35;
			float light = _FCLight.y + _FCLight.x * day;
			float3 c = g.rgb * g.a * light + rim * 0.35 * light * float3(0.75, 0.85, 0.95);
			float a = saturate(g.a + rim * 0.35);
			if (side > 0) c += pow(saturate(dot(n, normalize(sun + eye))), 180) * day * 0.55;
			float4 b = tex2D(_MainTex, i.uv);
			b.a *= _UseTex;
			c = lerp(c, b.rgb * (_FCLight.y + _FCLight.x * day * (0.25 + 0.75 * saturate(dot(n, sun)))), b.a); a = lerp(a, 1, b.a);
			return float4(c, a) * clear;
		}
		ENDCG
		Pass { Cull Front CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			float4 frag (v2f i) : SV_Target { return Pane(i, -1); }
			ENDCG }
		Pass { Cull Back CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			float4 frag (v2f i) : SV_Target { return Pane(i, 1); }
			ENDCG }
	}
	Fallback Off
}
