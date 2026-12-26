// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Light layer for Realistic Mirrors and Shades (PlanetLight.cs). Drawn over a planet with the planet's own mesh, as an extra
// material: multiplies what the game drew by (light wanted / light the game gave), so surface, sea and clouds all follow.
// Built into embedded\planetlight.bundle with Unity 2022.3.22f1 (shader\BuildPlanetLight.cs).
Shader "Grimacester/PlanetLight"
{
	Properties
	{
		_Amb ("Game ambient", Float) = 0.129
		_SunLight ("Game sunlight", Float) = 0.8
		_Day ("Day side multiplier", Float) = 1
		_Mirror ("Mirror light at the day/night line", Float) = 0
		_ReachCos ("Sine of the angle mirror light reaches past the line", Float) = 0.82
		_NightAxis ("Mirrors behind the body: its spin axis (world), w = 1 on", Vector) = (0,0,1,0)
		_NightWidth ("Half width of the dark sliver and where its soft edge ends (radians)", Vector) = (0.26,0.6,0,0)
		_CityMode ("0 none, 1 colony lights, 2 fixed map", Float) = 0
		_FacilitiesLights ("FacilitiesLights", Float) = 0
		_RimPower ("RimPower", Float) = 0
		_RimColor ("RimColor", Vector) = (0,0,0,0)
		_PredefinedLights ("PredefinedLights", 2D) = "black" {}
		_ColonizeLights ("ColonizeLights", 2D) = "black" {}
		_DissolveTexture ("DissolveTexture", 2D) = "white" {}
		_LightsColor ("LightsColor", Vector) = (0,0,0,0)
		_Clouds ("Clouds", 2D) = "black" {}
		_CloudsIntensity ("CloudsIntensity", Float) = 0
		_CloudsRotation ("CloudsRotation", Float) = 0
		_CloudsColor ("CloudsColor", Vector) = (1,1,1,1)
		_DissolveTiling ("DissolveTiling", Vector) = (0.5,0.6,0,0)
	}
	SubShader
	{
		Tags { "RenderType"="Transparent" "Queue"="Transparent-480" "IgnoreProjector"="True" }
		CGINCLUDE
		#include "UnityCG.cginc"

		float4 SystemCenterPosition; // set by the game every step: where its Sun is
		float _Amb, _SunLight, _Day, _Mirror, _ReachCos, _CityMode, _FacilitiesLights, _RimPower, _CloudsIntensity, _CloudsRotation;
		float4 _NightAxis, _NightWidth, _LightsColor, _RimColor, _CloudsColor, _DissolveTiling, _PredefinedLights_ST;
		sampler2D _PredefinedLights, _ColonizeLights, _DissolveTexture, _Clouds;

		struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 wp : TEXCOORD1; float3 n : TEXCOORD2; float3 op : TEXCOORD3; float3 on : TEXCOORD4; };

		v2f vert (appdata_base v)
		{
			v2f o;
			o.pos = UnityObjectToClipPos(v.vertex);
			o.wp = mul(unity_ObjectToWorld, v.vertex).xyz;
			o.n = UnityObjectToWorldNormal(v.normal);
			o.uv = v.texcoord.xy;
			o.op = v.vertex.xyz; o.on = v.normal;
			return o;
		}

		// the planet shader's city lights at this spot, 0-1, clouds and daylight taken off (same formula as the game's)
		float3 City (v2f i, float ndl)
		{
			if (_CityMode < 0.5 || (_CityMode < 1.5 && _FacilitiesLights <= 0)) return 0;
			float3 n = normalize(i.on), s = sign(n), w2 = n * n, w4 = w2 * w2, w8 = w4 * w4;
			float3 wd = w8 * w2; wd /= wd.x + wd.y + wd.z + 1e-5;
			float2 a = float2(i.op.z * s.x, i.op.y), b = float2(i.op.x * s.y, i.op.z), c = float2(-i.op.x * s.z, i.op.y);
			float2 t = _DissolveTiling.xy;
			float d = max(1e-4, tex2D(_DissolveTexture, a * t).r * wd.x + tex2D(_DissolveTexture, b * t).r * wd.y + tex2D(_DissolveTexture, c * t).r * wd.z);
			float3 l;
			if (_CityMode > 1.5) l = tex2D(_PredefinedLights, i.uv * _PredefinedLights_ST.xy + _PredefinedLights_ST.zw).rgb;
			else
			{
				float3 wl = w8 * w8 * w4; wl /= wl.x + wl.y + wl.z + 1e-5;
				l = tex2D(_ColonizeLights, a).a * wl.x + tex2D(_ColonizeLights, b).a * wl.y + tex2D(_ColonizeLights, c).a * wl.z;
				l *= saturate(14 * min(1, pow(d, 18 * (1 - saturate(_FacilitiesLights)))));
			}
			float cov = saturate(_CloudsIntensity), tex = lerp(tex2D(_Clouds, i.uv + float2(_CloudsRotation, 0)).a, 1, 0.25 * cov);
			float v = min(1, 10 * pow(d, 18 * (0.4 - 0.40404 * (cov - 0.01)))) + min(1, 10 * pow(d, 18 * (1 - min(70 * cov, 0.7))));
			float cloud = saturate(cov * _CloudsColor.a * 100) * saturate(tex * min(1, v));
			return saturate(l * (1 - 0.4 * cloud) - saturate(5 * ndl));
		}

		// mirror light: strongest around the day/night line, fading into the day (the Sun takes over) and to nothing _ReachCos into the night
		// With mirrors behind the body the whole night side is lit, except a dark sliver from pole to pole around midnight. It is bounded by
		// two meridians, like a cat's eye, so every latitude turns through the same short night.
		float MirrorLight (float ndl, float3 n, float3 toSun)
		{
			if (_NightAxis.w > 0.5)
			{
				float3 a = _NightAxis.xyz, s = toSun - a * dot(toSun, a), m = n - a * dot(n, a);
				float fromMidnight = acos(clamp(-dot(s, m) / max(length(s) * length(m), 1e-5), -1, 1));
				return _Mirror * (ndl > 0 ? 1 - ndl : 1) * smoothstep(_NightWidth.x, _NightWidth.y, fromMidnight);
			}
			float x = saturate(1 + ndl / max(_ReachCos, 0.01));
			return _Mirror * (ndl > 0 ? 1 - ndl : x * x * (3 - 2 * x));
		}
		ENDCG
		Pass
		{
			// result = 2 x layer x planet: brightens up to 2x even without an HDR target, more with one
			Blend DstColor SrcColor, Zero One
			ZWrite Off
			ZTest LEqual
			Offset -1, -1
			Cull Back
			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			#pragma target 3.0
			float4 frag (v2f i) : SV_Target
			{
				float3 n = normalize(i.n), toSun = normalize(SystemCenterPosition.xyz - i.wp), toEye = normalize(_WorldSpaceCameraPos - i.wp);
				float ndl = dot(n, toSun), day = saturate(ndl);
				// the game's edge glow on the night side, as if it were light on a mid-grey surface, so it is not blown up
				float rim = dot(_RimColor.rgb, 1.0 / 3) * pow(saturate(1 - dot(n, toEye)), max(_RimPower, 0.01)) * saturate(1 - 5 * ndl) / 0.35;
				float now = _Amb + _SunLight * day + rim;
				float want = _Amb + _SunLight * day * _Day + MirrorLight(ndl, n, toSun) + rim;
				float3 f = want / max(now, 0.02);
				// city lights the game drew glow by themselves: not multiplied
				if (_LightsColor.a < 0.5) f = lerp(f, 1, City(i, ndl));
				return float4(f * 0.5, 1);
			}
			ENDCG
		}
		Pass
		{
			// Mirror worlds: PlanetLight.cs turns the game's city lights off there and this draws them, the same way
			// (light x light x colour / 2), but fading out where mirrors light the ground.
			Blend One One, Zero One
			ZWrite Off
			ZTest LEqual
			Offset -1, -1
			Cull Back
			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			#pragma target 3.0
			float4 frag (v2f i) : SV_Target
			{
				if (_LightsColor.a < 0.5) return 0;
				float3 n = normalize(i.n), toSun = normalize(SystemCenterPosition.xyz - i.wp);
				float ndl = dot(n, toSun);
				float3 c = City(i, ndl);
				float dark = 1 - smoothstep(0.02, 0.35, MirrorLight(ndl, n, toSun) / max(_SunLight, 0.01));
				return float4(c * c * _LightsColor.rgb * 0.5 * dark, 0);
			}
			ENDCG
		}
	}
	Fallback Off
}
