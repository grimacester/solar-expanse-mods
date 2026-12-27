// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Floating city: hull, frame, pads and everything inside. Fades out into the clouds at the bottom.
Shader "Grimacester/FloatingCitySolid"
{
	Properties
	{
		_MainTex ("Colour", 2D) = "white" {}
		_Color ("Tint", Color) = (1,1,1,1)
		[Normal] _BumpMap ("Normal", 2D) = "bump" {}
		_MetallicGlossMap ("Metallic (R) Smoothness (A)", 2D) = "black" {}
		_OcclusionMap ("Occlusion", 2D) = "white" {}
		_EmissionMap ("Lit windows", 2D) = "black" {}
		_Glow ("Window brightness at night", Float) = 1.5
		_CityFill ("Warm glow of the lit city on itself at night", Float) = 0
		_ProcWindows ("Rough model only: made-up windows", Float) = 0
	}
	SubShader
	{
		Tags { "Queue"="Transparent-470" "RenderType"="Transparent" "IgnoreProjector"="True" }
		Cull Back
		CGINCLUDE
		#include "FloatingCity.cginc"
		#pragma target 3.0
		sampler2D _MainTex, _BumpMap, _MetallicGlossMap, _OcclusionMap, _EmissionMap;
		float4 _MainTex_ST, _Color; float _Glow, _ProcWindows, _CityFill;
		struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 wp : TEXCOORD1; float3 n : TEXCOORD2; float4 t : TEXCOORD3; float3 op : TEXCOORD4; float4 col : COLOR; };
		v2f vert (appdata_full v)
		{
			v2f o;
			o.pos = UnityObjectToClipPos(v.vertex);
			o.wp = mul(unity_ObjectToWorld, v.vertex).xyz;
			o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
			o.n = UnityObjectToWorldNormal(v.normal);
			o.t = float4(UnityObjectToWorldDir(v.tangent.xyz), v.tangent.w * unity_WorldTransformParams.w);
			o.op = v.vertex.xyz; o.col = v.color;
			return o;
		}
		ENDCG
		Pass
		{
			// depth first, so faded parts do not show the parts behind them
			ZWrite On ColorMask 0
			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			float4 frag (v2f i) : SV_Target { clip(OverClouds(i.wp) - 0.02); return 0; }
			ENDCG
		}
		Pass
		{
			ZWrite Off ZTest LEqual Blend SrcAlpha OneMinusSrcAlpha, Zero One
			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			float4 frag (v2f i) : SV_Target
			{
				clip(OverClouds(i.wp) - 0.02);
				float clear = ClearOfClouds(i.wp);
				float3 n = normalize(i.n), t = i.t.xyz;
				if (dot(t, t) > 0.01)
				{
					t = normalize(t - n * dot(n, t));
					float3 m = UnpackNormal(tex2D(_BumpMap, i.uv));
					n = normalize(t * m.x + cross(n, t) * i.t.w * m.y + n * m.z);
				}
				float3 alb = tex2D(_MainTex, i.uv).rgb * _Color.rgb * i.col.rgb;
				float4 mg = tex2D(_MetallicGlossMap, i.uv);
				float occ = tex2D(_OcclusionMap, i.uv).g;
				float3 sun = normalize(SystemCenterPosition.xyz - i.wp), eye = normalize(_WorldSpaceCameraPos - i.wp), up = normalize(i.wp - _FCPlanet.xyz);
				float day = Daylight(i.wp), ndl = saturate(dot(n, sun));
				float3 h = normalize(sun + eye);
				float gloss = mg.a, spec = pow(saturate(dot(n, h)), exp2(2 + 8 * gloss)) * (0.04 + 0.6 * gloss * gloss) * ndl;
				// sunlight, light the clouds throw back up, and the game's faint glow everywhere
				float sky = 0.14 + 0.52 * saturate(0.5 - 0.5 * dot(n, up)) + 0.10 * saturate(dot(n, up));
				float3 c = alb * (_FCLight.y * lerp(0.6, 1, day) * occ + _FCLight.x * day * (ndl + sky * occ)) + spec * day * _FCLight.x * lerp(1, alb, mg.r);
				float3 win = tex2D(_EmissionMap, i.uv).rgb;
				if (_ProcWindows > 0.5)
				{
					float3 q = floor(i.op * float3(9, 14, 9));
					win = (1 - i.col.a) * step(0.86, Hash(q.xy + q.z * 17.3)) * float3(1, 0.72, 0.42);
				}
				// from afar the single windows blur into a dim haze; keep the city as bright as the game's own city lights
				win *= 1 + 0.9 * _CityFill * clamp(log2(max(length(fwidth(i.uv)) * 2048, 1)) - 2.6, 0, 3);
				c += (win * _Glow + alb * float3(1, 0.78, 0.52) * 0.09 * _CityFill * occ) * (1 - day);
				return float4(c, clear);
			}
			ENDCG
		}
	}
	Fallback Off
}
