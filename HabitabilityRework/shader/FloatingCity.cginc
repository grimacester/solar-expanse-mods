// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Shared by the four floating city shaders. CityView.cs sets everything here once per frame.
#ifndef FLOATING_CITY_INCLUDED
#define FLOATING_CITY_INCLUDED
#include "UnityCG.cginc"

float4 SystemCenterPosition;   // set by the game every step: where its Sun is
float4 _FCPlanet;              // the planet's middle (world) and the radius of its cloud tops
float4 _FCLight;               // x sunlight, y ambient, z city width in map units, w how thick the air is drawn (0-1)
float4 _FCRoot, _FCAhead;       // where the group is and which way it goes
float4 _FCClock;               // x real seconds (blinking), y drift distance in city widths, z slow churn

// 0 at night, 1 by day, for the place the city stands. The game's Sun has no shadows, so without this it would light
// a city on the night side from below, straight through the planet.
float Daylight (float3 wp)
{
	float3 up = normalize(wp - _FCPlanet.xyz), sun = normalize(SystemCenterPosition.xyz - wp);
	return smoothstep(-0.08, 0.16, dot(up, sun));
}

float Hash (float2 p)
{
	float3 q = frac(p.xyx * float3(0.1031, 0.1030, 0.0973));
	q += dot(q, q.yzx + 33.33);
	return frac((q.x + q.y) * q.z);
}

float Noise (float2 p)
{
	float2 i = floor(p), f = p - i; f = f * f * (3 - 2 * f);
	return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y);
}

float Fbm (float2 p, int n)
{
	float s = 0, a = 0.5, sum = 0;
	for (int k = 0; k < n; k++) { s += a * Noise(p); sum += a; p = float2(1.6 * p.x + 1.2 * p.y + 7.1, -1.2 * p.x + 1.6 * p.y + 3.7); a *= 0.5; }
	return s / sum;
}

// 0 inside the clouds, 1 clear of them, with a soft ragged edge. What is behind shows through: the planet itself, so the
// haze always has the planet's own colour. The waves belong to the group (_FCRoot, _FCAhead) and only roll slowly: fixed to the
// planet, they swept across a travelling city and hid and showed its storage petals. Those lie 0.038 city widths up, always clear.
float ClearOfClouds (float3 wp)
{
	float w = max(_FCLight.z, 1e-5);
	float h = (length(wp - _FCPlanet.xyz) - _FCPlanet.w) / w;
	float3 up = normalize(_FCRoot.xyz - _FCPlanet.xyz), d = (wp - _FCRoot.xyz) / w * 5;
	float3 q = float3(dot(d, cross(up, _FCAhead.xyz)), dot(d, _FCAhead.xyz), dot(d, up));
	float n = Noise(q.xy + q.z * 0.7 + _FCClock.z) * 0.6 + Noise(q.yz * 2.1 - q.x + _FCClock.z * 1.7) * 0.4;
	return smoothstep(0, 0.030, h - (n * 0.034 - 0.027) * _FCLight.w);
}
#endif
