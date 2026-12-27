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

// Wisps of cloud lying over the cloud tops around the group, 0 to 1. at = city widths to the right of its middle and ahead.
// They belong to the group and only roll slowly: fixed to the planet, they would sweep across a travelling city.
float Mist (float2 at)
{
	float2 q = at * 3.1 + float2(0.35 * _FCClock.z, _FCClock.z);
	q += 0.9 * float2(Noise(q * 0.9 + 5.2), Noise(q * 0.9 + float2(1.3, 8.1)));
	return smoothstep(0.30, 0.72, Fbm(q, 3));
}

// Height over the cloud tops, in city widths.
float Height (float3 wp) { return (length(wp - _FCPlanet.xyz) - _FCPlanet.w) / max(_FCLight.z, 1e-5); }

// 0 inside the clouds, 1 clear of them: a soft edge just under the storage petals (those lie 0.038 city widths up).
// What is behind shows through: the planet itself, so the haze always has the planet's own colour.
float OverClouds (float3 wp) { return smoothstep(0, 0.040, Height(wp) + 0.012 * _FCLight.w); }

// The same, seen through the mist that lies around the city: thin billows up to a sixth of a city width high. Counts how much of
// it is between the eye and the spot, so the petals and the foot of the city stand in cloud but never vanish.
float ClearOfClouds (float3 wp)
{
	const float top = 0.17;
	float w = max(_FCLight.z, 1e-5), h = Height(wp), edge = OverClouds(wp);
	if (h > top || edge <= 0) return edge;
	float3 up = normalize(_FCRoot.xyz - _FCPlanet.xyz), right = cross(up, _FCAhead.xyz), d = (wp - _FCRoot.xyz) / w, eye = (_WorldSpaceCameraPos - wp) / w;
	float dist = length(eye); eye /= max(dist, 1e-5);
	float rise = max(dot(eye, normalize(wp - _FCPlanet.xyz)), 0.16);
	float way = min((top - max(h, 0)) / rise, dist), sum = 0;
	for (int k = 0; k < 4; k++)
	{
		float s = way * (k + 0.5) / 4; float3 q = d + eye * s;
		float m = Mist(float2(dot(q, right), dot(q, _FCAhead.xyz)));
		sum += (0.25 + 0.75 * m) * (1 - smoothstep(0.02 + 0.07 * m, 0.05 + (top - 0.05) * m, h + rise * s));
	}
	float veil = 0.80 * (1 - exp(-sum / 4 * way * 13 * (0.45 + 0.55 * _FCLight.w)));
	// against the sky there is no planet to show through
	float miss = (length(cross(wp - _FCPlanet.xyz, eye)) - _FCPlanet.w) / w;
	return edge * (1 - veil * (1 - smoothstep(-0.10, 0.02, miss)));
}
#endif
