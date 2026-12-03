"""Export XXLB's List mesh and authored motion tracks for the native details view.

Run with Windows x64 Python, numpy and Pillow:
python Tools/Companion/export_motion.py path/to/MajdataPlay
The Unity checkout supplies the offline Cubism evaluator. Only artwork and sampled
coordinates are packaged with MajMusic. All clips share the idle camera and floor.
"""
import argparse
import bisect
import ctypes as ct
import gzip
import json
import struct
from pathlib import Path

import numpy as np
from PIL import Image

CLIPS = ('待机', '触摸害羞k帧动画', '鼓励k帧动画', '哭哭k帧动画')
TILE = 1024
SIDE = 160
PRECISION = 64  # 1/64th of one reference-space pixel


def read_json(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


class Model:
    def __init__(self, assets):
        self.directory = assets / 'Models/xxlb'
        self.refs = read_json(next(self.directory.glob('*.model3.json')))['FileReferences']
        self.core = ct.CDLL(str(assets / 'Plugins/Live2D/Cubism/Plugins/Windows/x86_64/Live2DCubismCore.dll'))
        self.buffers = []  # Cubism uses both aligned allocations in place.
        data = (self.directory / self.refs['Moc']).read_bytes()
        memory = self.allocate(len(data))
        ct.memmove(memory, data, len(data))
        moc = self.function('ReviveMocInPlace', ct.c_void_p, ct.c_void_p, ct.c_uint)(memory, len(data))
        size = self.function('GetSizeofModel', ct.c_uint, ct.c_void_p)(moc)
        self.model = self.function('InitializeModelInPlace', ct.c_void_p, ct.c_void_p, ct.c_void_p, ct.c_uint)(moc, self.allocate(size), size)
        self.update = self.function('UpdateModel', None, ct.c_void_p)
        self.update(self.model)
        count = self.get('DrawableCount', ct.c_int)
        params = self.get('ParameterCount', ct.c_int)
        self.param_ids = {s.decode(): i for i, s in enumerate(self.get('ParameterIds', ct.POINTER(ct.c_char_p))[:params])}
        self.values = self.array('ParameterValues', ct.c_float, params)
        self.defaults = self.array('ParameterDefaultValues', ct.c_float, params).copy()
        self.ids = self.get('DrawableIds', ct.POINTER(ct.c_char_p))[:count]
        self.orders = self.array('RenderOrders', ct.c_int, count)
        self.order = np.argsort(self.orders, kind='stable')
        self.opacity = self.array('DrawableOpacities', ct.c_float, count)
        self.flags = self.array('DrawableDynamicFlags', ct.c_ubyte, count)
        self.texture_ids = self.array('DrawableTextureIndices', ct.c_int, count)
        counts = self.array('DrawableVertexCounts', ct.c_int, count)
        self.points = self.mesh_arrays('DrawableVertexPositions', ct.c_float, counts, 2)
        self.uv = self.mesh_arrays('DrawableVertexUvs', ct.c_float, counts, 2)
        self.indices = self.mesh_arrays('DrawableIndices', ct.c_ushort, self.array('DrawableIndexCounts', ct.c_int, count), 1)
        assert not self.array('DrawableMaskCounts', ct.c_int, count).any()
        assert not (self.array('DrawableConstantFlags', ct.c_ubyte, count) & 3).any()  # normal blending

    def allocate(self, size):
        block = ct.create_string_buffer(size + 63)
        self.buffers.append(block)
        return (ct.addressof(block) + 63) & ~63

    def function(self, name, result, *args):
        function = getattr(self.core, 'csm' + name)
        function.argtypes, function.restype = args, result
        return function

    def get(self, name, result):
        return self.function('Get' + name, result, ct.c_void_p)(self.model)

    def array(self, name, element, length):
        return np.ctypeslib.as_array(self.get(name, ct.POINTER(element)), shape=(length,))

    def mesh_arrays(self, name, element, counts, columns):
        pointers = self.get(name, ct.POINTER(ct.POINTER(element)))
        return [np.ctypeslib.as_array(pointers[i], shape=(int(n)*columns,)).reshape(-1, columns) for i, n in enumerate(counts)]


def cubic(points, t):
    u = 1 - t
    a, b, c, d = points
    return u*u*u*a + 3*u*u*t*b + 3*u*t*t*c + t*t*t*d


class Curve:
    def __init__(self, raw):
        start, values = raw[:2], iter(raw[2:])
        self.ends, self.spans = [], []
        for kind in values:
            points = [start] + [(next(values), next(values)) for _ in range(3 if kind == 1 else 1)]
            start = points[-1]
            self.ends.append(start[0])
            self.spans.append((kind, points))
        self.last = start[1]

    def at(self, seconds):
        i = bisect.bisect_right(self.ends, seconds)
        if i == len(self.spans):
            return self.last
        kind, points = self.spans[i]
        (begin, initial), (end, final) = points[0], points[-1]
        if kind == 0:
            return initial + (final - initial) * np.clip((seconds - begin) / (end - begin), 0, 1)
        if kind != 1:
            return initial if kind == 2 else final
        xs, ys = zip(*points)
        low, high = 0., 1.
        for _ in range(16):
            mid = (low + high) * .5
            if cubic(xs, mid) < seconds:
                low = mid
            else:
                high = mid
        return cubic(ys, (low + high) * .5)


def sample(model, name):
    motion = read_json(model.directory / 'Animations' / (name + '.motion3.json'))
    duration = motion['Meta']['Duration']
    curves = [(model.param_ids[c['Id']], Curve(c['Segments'])) for c in motion['Curves']
              if c['Target'] == 'Parameter' and c['Id'] in model.param_ids]
    positions, opacity, bounds = [], [], []
    for seconds in np.linspace(0, duration, round(duration * motion['Meta']['Fps']) + 1):
        model.values[:] = model.defaults
        for i, curve in curves:
            model.values[i] = curve.at(seconds)
        model.update(model.model)
        assert np.array_equal(model.order, np.argsort(model.orders, kind='stable'))
        alpha = (model.opacity * ((model.flags & 1) != 0))[model.order]
        visible = np.concatenate([model.points[i] for i, a in zip(model.order, alpha) if a > .001])
        bounds.extend((visible.min(axis=0), visible.max(axis=0)))
        positions.append(np.concatenate([model.points[k] for k in model.order]))
        opacity.append(np.rint(alpha * 255).astype('u1'))
    positions = np.array(positions)
    if name == CLIPS[0]:
        # The authored idle endpoints differ slightly. Ease the subpixel offset out over its last six keys.
        tail = 6
        weights = np.linspace(0, 1, tail + 1)
        weights = (weights * weights * (3 - 2 * weights))[:, None, None]
        positions[-tail-1:] += weights * (positions[0] - positions[-1])
    return duration, positions, np.array(opacity), np.min(bounds, axis=0), np.max(bounds, axis=0)


def export(root, output):
    model = Model(root / 'Assets')
    clips = [sample(model, name) for name in CLIPS]
    low, high = clips[0][-2:]
    scale = SIDE * .96 / max(high - low)
    axis = np.array([scale, -scale]); origin = np.array([SIDE/2 - (high[0]+low[0])*scale/2, SIDE*.98 + low[1]*scale])
    low = np.min([c[-2] for c in clips], axis=0); high = np.max([c[-1] for c in clips], axis=0)
    corners = np.array([low, high]) * axis + origin
    bounds = (*np.floor(corners.min(axis=0) - 1), *np.ceil(corners.max(axis=0) + 1))
    atlas = Image.new('RGBA', (TILE * len(model.refs['Textures']), TILE))
    for i, name in enumerate(model.refs['Textures']):
        with Image.open(model.directory / name) as image:
            atlas.paste(image.convert('RGBA').resize((TILE, TILE), Image.Resampling.LANCZOS), (i*TILE, 0))
    atlas.save(output / 'list-texture.webp', lossless=True, method=5)
    vertices, uvs, triangles, parts = 0, [], [], bytearray()
    for k in model.order:
        n = len(model.points[k])
        eye = 0
        if model.ids[k] in (b'ArtMesh26', b'ArtMesh27'):
            eye = 1  # pointer eyes
        elif model.ids[k] in (b'ArtMesh24', b'ArtMesh25', b'ArtMesh58', b'ArtMesh61'):
            eye = 2  # alternate closed, crying or shy eyes
        parts.extend(struct.pack('<HB', n, eye))
        uv = model.uv[k].copy(); uv[:, 0] += model.texture_ids[k]; uv[:, 1] = 1 - uv[:, 1]
        uvs.append(uv*TILE); triangles.extend(vertices + model.indices[k].ravel()); vertices += n
    with (output / 'list-motion.gz').open('wb') as file, gzip.GzipFile(fileobj=file, mode='wb', mtime=0) as out:
        out.write(struct.pack('<4sHHHH4f', b'XLB1', vertices, len(triangles), len(model.order), len(clips), *bounds))
        out.write(parts); out.write(np.concatenate(uvs).astype('<f4').tobytes()); out.write(np.array(triangles, dtype='<u2').tobytes())
        for duration, points, opacity, _, _ in clips:
            fixed = np.rint((points * axis + origin) * PRECISION)
            assert np.max(np.abs(fixed)) < 32767
            fixed = fixed.astype('<i2'); fixed[1:] = np.diff(fixed, axis=0)
            out.write(struct.pack('<fH', duration, len(points))); out.write(fixed.tobytes()); out.write(opacity.tobytes())
    print(f'{vertices} vertices, {len(triangles)//3} triangles, sample counts {[len(c[1]) for c in clips]}, shared bounds {bounds}')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('unity_checkout', type=Path)
    parser.add_argument('--output', type=Path, default=Path(__file__).resolve().parents[2] / 'MajMusic.Presentation/Assets/Xxlb')
    args = parser.parse_args()
    export(args.unity_checkout.resolve(), args.output)
