#!/usr/bin/env python3
"""PMX の IK 定義を JSON に書き出す。

使い方:
    python3 tools/pmx_ik.py <model.pmx> <out.ik.json>

出力は MmdRuntime.GrantBone（付与と IK を変形順に解決する）が読む形式。
角度（limitAngle, min, max）は PMX のまま（ラジアン、MMD 座標系）。座標系の変換は読み込み側で行う。
読み込み側が座標系の対応を検算できるよう、IK に関わるボーンの PMX 上の位置も書き出す。
"""
import json
import os
import sys

from pmx_grants import FLAG_AFTER_PHYSICS, read_bones, safe_repo_path


def main():
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    src_path = safe_repo_path(sys.argv[1])
    out_path = safe_repo_path(sys.argv[2])
    if not os.path.isfile(src_path):
        sys.exit('input file not found: ' + sys.argv[1])
    version, bones = read_bones(src_path)

    iks = []
    used = set()
    for b in bones:
        ik = b['ik']
        if ik is None:
            continue
        links = []
        for link, lo, hi in ik['links']:
            entry = {'bone': bones[link]['name'], 'hasLimit': lo is not None}
            if lo is not None:
                entry['min'] = [round(v, 6) for v in lo]
                entry['max'] = [round(v, 6) for v in hi]
            links.append(entry)
            used.add(link)
        iks.append({
            'bone': b['name'],
            'target': bones[ik['target']]['name'],
            'loop': ik['loop'],
            'limitAngle': round(ik['limitAngle'], 6),
            'afterPhysics': bool(b['flags'] & FLAG_AFTER_PHYSICS),
            'layer': b['layer'],
            'pmxIndex': b['index'],
            'links': links,
        })
        used.add(b['index'])
        used.add(ik['target'])
    iks.sort(key=lambda e: (e['afterPhysics'], e['layer'], e['pmxIndex']))

    positions = [{'name': bones[i]['name'], 'position': [round(v, 6) for v in bones[i]['position']]}
                 for i in sorted(used)]

    out = {'pmxVersion': round(version, 1), 'iks': iks, 'positions': positions}
    with open(out_path, 'w', encoding='utf-8', newline='\n') as fp:
        json.dump(out, fp, ensure_ascii=False, indent=2)
        fp.write('\n')
    print(f'{len(iks)} IK chains -> {out_path}')


if __name__ == '__main__':
    main()
