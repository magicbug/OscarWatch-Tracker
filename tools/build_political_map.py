"""
Builds OscarWatch/Assets/Maps/world_map_political.png from Natural Earth 50m Admin 0 countries.

Natural Earth is public domain:
  https://www.naturalearthdata.com/about/terms-of-use/

The output is an equirectangular political map, 4096 x 2048, matching world_map.jpg.

Usage:
  python tools/build_political_map.py
  python tools/build_political_map.py path/to/ne_50m_admin_0_countries.geojson

If the GeoJSON path is omitted, the script downloads the Natural Earth file into
tools/.cache/ (not committed).
"""
from __future__ import annotations

import json
import sys
import urllib.request
from pathlib import Path

from PIL import Image, ImageDraw
from shapely.geometry import GeometryCollection, MultiPolygon, Polygon, box, shape
from shapely.validation import make_valid

WIDTH = 4096
HEIGHT = 2048
OCEAN = (62, 118, 168)
BORDER = (48, 48, 52)
LAKE = (62, 118, 168)
# Soft political fills. Neighbours differ because Natural Earth MAPCOLOR7 is a 7-colouring.
FILLS = {
    1: (214, 196, 142),
    2: (186, 168, 122),
    3: (168, 196, 142),
    4: (196, 162, 158),
    5: (166, 176, 198),
    6: (198, 186, 156),
    7: (176, 196, 176),
}
DEFAULT_FILL = FILLS[1]
GEOJSON_URL = (
    "https://raw.githubusercontent.com/nvkelso/natural-earth-vector/"
    "master/geojson/ne_50m_admin_0_countries.geojson"
)

ROOT = Path(__file__).resolve().parents[1]
CACHE = ROOT / "tools" / ".cache" / "ne_50m_admin_0_countries.geojson"
OUTPUT = ROOT / "OscarWatch" / "Assets" / "Maps" / "world_map_political.png"


def lonlat_to_px(lon: float, lat: float) -> tuple[float, float]:
    x = (lon + 180.0) / 360.0 * WIDTH
    y = (90.0 - lat) / 180.0 * HEIGHT
    return x, y


def ring_to_px(coords) -> list[tuple[float, float]]:
    return [lonlat_to_px(lon, lat) for lon, lat, *_ in coords]


def iter_polygons(geom):
    if geom is None or geom.is_empty:
        return
    if isinstance(geom, Polygon):
        yield geom
        return
    if isinstance(geom, (MultiPolygon, GeometryCollection)):
        for part in geom.geoms:
            yield from iter_polygons(part)


def ring_crosses_dateline(coords) -> bool:
    previous = None
    for lon, lat, *_ in coords:
        if previous is not None and abs(lon - previous) > 180.0:
            return True
        previous = lon
    return False


def polygon_crosses_dateline(polygon: Polygon) -> bool:
    if ring_crosses_dateline(polygon.exterior.coords):
        return True
    return any(ring_crosses_dateline(hole.coords) for hole in polygon.interiors)


def split_dateline(geom):
    """Split only polygons whose rings jump across the antimeridian.

    A wide bounding box is not enough: Antarctica spans the whole map and must
    stay one fill, otherwise a false border appears down the middle.
    """
    if geom is None or geom.is_empty:
        return geom

    parts = []
    changed = False
    for polygon in iter_polygons(geom):
        if not polygon_crosses_dateline(polygon):
            parts.append(polygon)
            continue
        changed = True
        west = polygon.intersection(box(-180.0, -90.0, 0.0, 90.0))
        east = polygon.intersection(box(0.0, -90.0, 180.0, 90.0))
        parts.extend(part for part in (west, east) if not part.is_empty)

    if not changed:
        return geom
    if not parts:
        return geom
    if len(parts) == 1:
        return parts[0]
    return GeometryCollection(parts)


def load_geojson(path: Path) -> dict:
    with path.open(encoding="utf-8") as handle:
        return json.load(handle)


def ensure_geojson(path: Path | None) -> Path:
    if path is not None:
        return path
    if CACHE.exists():
        return CACHE
    CACHE.parent.mkdir(parents=True, exist_ok=True)
    print(f"Downloading {GEOJSON_URL}")
    urllib.request.urlretrieve(GEOJSON_URL, CACHE)
    return CACHE


def fill_for(properties: dict) -> tuple[int, int, int]:
    raw = properties.get("MAPCOLOR7")
    try:
        key = int(raw)
    except (TypeError, ValueError):
        return DEFAULT_FILL
    return FILLS.get(key, DEFAULT_FILL)


def draw_polygon(draw: ImageDraw.ImageDraw, polygon: Polygon, fill: tuple[int, int, int]) -> None:
    if polygon.is_empty or polygon.area == 0:
        return
    exterior = ring_to_px(polygon.exterior.coords)
    if len(exterior) >= 3:
        draw.polygon(exterior, fill=fill)
    for hole in polygon.interiors:
        hole_px = ring_to_px(hole.coords)
        if len(hole_px) >= 3:
            draw.polygon(hole_px, fill=LAKE)


def draw_ring_borders(draw: ImageDraw.ImageDraw, coords) -> None:
    points = list(coords)
    for index in range(1, len(points)):
        lon1, lat1, *_ = points[index - 1]
        lon2, lat2, *_ = points[index]
        if abs(lon2 - lon1) > 180.0:
            continue
        draw.line(
            [lonlat_to_px(lon1, lat1), lonlat_to_px(lon2, lat2)],
            fill=BORDER,
            width=2,
        )


def draw_borders(draw: ImageDraw.ImageDraw, polygon: Polygon) -> None:
    if polygon.is_empty:
        return
    draw_ring_borders(draw, polygon.exterior.coords)
    for hole in polygon.interiors:
        draw_ring_borders(draw, hole.coords)


def build(geojson_path: Path, output_path: Path) -> None:
    data = load_geojson(geojson_path)
    image = Image.new("RGB", (WIDTH, HEIGHT), OCEAN)
    draw = ImageDraw.Draw(image)

    prepared = []
    for feature in data.get("features", []):
        geom = feature.get("geometry")
        if not geom:
            continue
        original = make_valid(shape(geom))
        prepared.append((original, split_dateline(original), fill_for(feature.get("properties") or {})))

    for _, fill_geom, fill in prepared:
        for polygon in iter_polygons(fill_geom):
            draw_polygon(draw, polygon, fill)

    for original, _, _ in prepared:
        for polygon in iter_polygons(original):
            draw_borders(draw, polygon)

    output_path.parent.mkdir(parents=True, exist_ok=True)
    image.save(output_path, format="PNG", optimize=True)
    print(f"Wrote {output_path} ({output_path.stat().st_size} bytes)")


def main(argv: list[str]) -> int:
    source = Path(argv[1]) if len(argv) > 1 else None
    geojson_path = ensure_geojson(source)
    build(geojson_path, OUTPUT)
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
