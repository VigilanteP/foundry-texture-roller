#!/usr/bin/env python3
"""Fail unless the shader bundle carries instanced variants of the
convergence shader in every pass RollBatcher draws. Unity strips
INSTANCING_ON silently when no material in the bundle uses instancing, and
nothing at runtime reports it (every bundle before 2026-12-27 shipped that
way). Run with a python that has UnityPy.

  check_bundle.py <peter.textureroller_bundle>
"""
import sys
import UnityPy

problems = ["convergence shader not found"]
for obj in UnityPy.load(sys.argv[1]).objects:
    if obj.type.name != "Shader": continue
    form = obj.read_typetree()["m_ParsedForm"]
    if form["m_Name"] != "Troller/Convergence": continue
    names = form["m_KeywordNames"]; problems = []
    for index, shader_pass in enumerate(form["m_SubShaders"][0]["m_Passes"]):
        counts = {"instanced": 0, "instanced + _TINTMASK": 0}
        for program in ("progVertex", "progFragment"):
            subs = list(shader_pass[program].get("m_SubPrograms", []))
            for tier in shader_pass[program].get("m_PlayerSubPrograms", []): subs += tier
            for sub in subs:
                words = {names[i] for i in sub.get("m_KeywordIndices", [])}
                if "INSTANCING_ON" in words:
                    counts["instanced"] += 1
                    counts["instanced + _TINTMASK"] += "_TINTMASK" in words
        label = shader_pass["m_State"]["m_Name"]
        print(f"pass {index} {label}: {counts}")
        if label in ("DEFERRED", "ShadowCaster") and not counts["instanced"]:
            problems.append(f"{label} has no INSTANCING_ON variants")
if problems: sys.exit("BUNDLE CHECK FAILED: " + "; ".join(problems))
print("bundle ok")
