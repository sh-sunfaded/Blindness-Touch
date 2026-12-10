#!/usr/bin/env python3
"""PMX のボーン付与（回転付与・移動付与）を JSON に書き出す。

使い方:
    python3 tools/pmx_grants.py <model.pmx> <out.grants.json>

出力は MmdRuntime.GrantBone が読む形式。並びは PMX の変形順（変形階層 → ボーンインデックス）。
PMX 2.0 / 2.1 のボーン定義までを読み、頂点・面・材質は読み飛ばす。
"""
import json
import os
import struct
import sys

FLAG_TAIL_BONE = 0x0001
FLAG_IK = 0x0020
FLAG_LOCAL_GRANT = 0x0080
FLAG_ROTATE_GRANT = 0x0100
FLAG_MOVE_GRANT = 0x0200
FLAG_FIXED_AXIS = 0x0400
FLAG_LOCAL_AXIS = 0x0800
FLAG_AFTER_PHYSICS = 0x1000
FLAG_EXTERNAL_PARENT = 0x2000


def repo_root():
    """リポジトリ直下（tools/ の親ディレクトリ）の実パス。"""
    return os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def safe_repo_path(path):
    """コマンドライン引数のパスをリポジトリ直下に制限する（パストラバーサル対策）。

    相対パスはリポジトリ直下基準で解決し、絶対パスはそのまま realpath に正規化する。
    正規化後のパスがリポジトリ直下から逸脱する場合は拒否する。
    """
    root = os.path.realpath(repo_root())
    p = os.path.realpath(path if os.path.isabs(path) else os.path.join(root, path))
    if os.path.commonpath([root, p]) != root:
        raise ValueError('path escapes repository root: ' + path)
    return p


class Reader:
    def __init__(self, data):
        self.b = data
        self.o = 0

    def read(self, fmt):
        v = struct.unpack_from('<' + fmt, self.b, self.o)
        self.o += struct.calcsize('<' + fmt)
        return v

    def skip(self, n):
        self.o += n


def read_bones(path):
    with open(safe_repo_path(path), 'rb') as fp:
        data = fp.read()
    r = Reader(data)
    if r.b[:4] != b'PMX ':
        raise ValueError('not a PMX file: ' + path)
    r.skip(4)
    version, = r.read('f')
    n_globals, = r.read('B')
    g = r.read('B' * n_globals)
    enc, add_uv, v_sz, t_sz, m_sz, b_sz = g[:6]

    def text():
        n, = r.read('i')
        s = r.b[r.o:r.o + n]
        r.skip(n)
        return s.decode('utf-16-le' if enc == 0 else 'utf-8')

    def index(size):
        return r.read({1: 'b', 2: 'h', 4: 'i'}[size])[0]

    for _ in range(4):  # model name jp/en, comment jp/en
        text()

    n, = r.read('i')  # vertices
    for _ in range(n):
        r.skip(32 + 16 * add_uv)
        t, = r.read('B')
        r.skip({0: b_sz, 1: 2 * b_sz + 4, 2: 4 * b_sz + 16, 3: 2 * b_sz + 4 + 36, 4: 4 * b_sz + 16}[t])
        r.skip(4)
    n, = r.read('i')  # faces
    r.skip(n * v_sz)
    n, = r.read('i')  # textures
    for _ in range(n):
        text()
    n, = r.read('i')  # materials
    for _ in range(n):
        text(); text()
        r.skip(16 + 12 + 4 + 12 + 1 + 16 + 4 + 2 * t_sz + 1)
        toon_shared, = r.read('B')
        r.skip(t_sz if toon_shared == 0 else 1)
        text()
        r.skip(4)

    n, = r.read('i')  # bones
    bones = []
    for i in range(n):
        name = text()
        text()
        position = r.read('3f')
        index(b_sz)  # parent
        layer, = r.read('i')
        flags, = r.read('H')
        if flags & FLAG_TAIL_BONE:
            index(b_sz)
        else:
            r.skip(12)
        grant = None
        if flags & (FLAG_ROTATE_GRANT | FLAG_MOVE_GRANT):
            src = index(b_sz)
            rate, = r.read('f')
            grant = (src, rate)
        if flags & FLAG_FIXED_AXIS:
            r.skip(12)
        if flags & FLAG_LOCAL_AXIS:
            r.skip(24)
        if flags & FLAG_EXTERNAL_PARENT:
            r.skip(4)
        ik = None
        if flags & FLAG_IK:
            target = index(b_sz)
            loop, = r.read('i')
            limit_angle, = r.read('f')
            n_links, = r.read('i')
            links = []
            for _ in range(n_links):
                link = index(b_sz)
                has_limit, = r.read('B')
                lo = hi = None
                if has_limit:
                    lo = r.read('3f')
                    hi = r.read('3f')
                links.append((link, lo, hi))
            ik = {'target': target, 'loop': loop, 'limitAngle': limit_angle, 'links': links}
        bones.append({'index': i, 'name': name, 'position': position, 'layer': layer, 'flags': flags,
                      'grant': grant, 'ik': ik})
    return version, bones


def main():
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    src_path = safe_repo_path(sys.argv[1])
    out_path = safe_repo_path(sys.argv[2])
    if not os.path.isfile(src_path):
        sys.exit('input file not found: ' + sys.argv[1])
    version, bones = read_bones(src_path)

    grants = []
    for b in bones:
        if b['grant'] is None:
            continue
        src, rate = b['grant']
        f = b['flags']
        grants.append({
            'target': b['name'],
            'source': bones[src]['name'],
            'rate': round(rate, 6),
            'rotate': bool(f & FLAG_ROTATE_GRANT),
            'move': bool(f & FLAG_MOVE_GRANT),
            'local': bool(f & FLAG_LOCAL_GRANT),
            'afterPhysics': bool(f & FLAG_AFTER_PHYSICS),
            'layer': b['layer'],
            'pmxIndex': b['index'],
        })
    # PMX の変形順：変形階層 → インデックス（物理後変形は最後）
    grants.sort(key=lambda g: (g['afterPhysics'], g['layer'], g['pmxIndex']))

    out = {'pmxVersion': round(version, 1), 'grants': grants}
    with open(out_path, 'w', encoding='utf-8', newline='\n') as fp:
        json.dump(out, fp, ensure_ascii=False, indent=2)
        fp.write('\n')
    print(f'{len(grants)} grants -> {out_path}')


if __name__ == '__main__':
    main()
