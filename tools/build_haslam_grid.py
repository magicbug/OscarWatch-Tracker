"""
Builds OscarWatch.Core/Eme/Data/Haslam408Grid.bin from the 2014 reprocessed Haslam 408 MHz map.

Source map (public data, cite Remazeilles et al. 2015, MNRAS 451, 4311):
  https://lambda.gsfc.nasa.gov/data/foregrounds/haslam_2014/haslam408_dsds_Remazeilles2014.fits

Usage:
  python tools/build_haslam_grid.py path/to/haslam408_dsds_Remazeilles2014.fits OscarWatch.Core/Eme/Data/Haslam408Grid.bin

Output layout (little endian):
  uint16 columns (180)   galactic longitude cells, centres 1, 3, ... 359 degrees
  uint16 rows (90)       galactic latitude cells, centres -89, -87, ... +89 degrees
  uint16 scale (10000)   stored value = round(log10(T408 in kelvin) * scale)
  uint16[rows * columns] row major, latitude -89 first
"""
import struct
import sys

import numpy as np

COLUMNS = 180
ROWS = 90
SCALE = 10000
SUBSAMPLES = 4  # per axis per 2 degree cell, so each cell averages 16 map samples


def read_healpix_ring(path):
    with open(path, "rb") as f:
        def header():
            cards = []
            while True:
                block = f.read(2880)
                for i in range(0, 2880, 80):
                    card = block[i:i + 80].decode("ascii")
                    cards.append(card)
                    if card.startswith("END"):
                        return cards

        header()  # primary HDU, no data
        table = header()
        keys = {}
        for card in table:
            if "=" in card[:10]:
                key, _, rest = card.partition("=")
                keys[key.strip()] = rest.split("/")[0].strip().strip("'").strip()
        nside = int(keys["NSIDE"])
        assert keys["ORDERING"] == "RING", keys["ORDERING"]
        assert keys["COORDSYS"] == "GALACTIC", keys["COORDSYS"]
        npix = 12 * nside * nside
        data = np.fromfile(f, dtype=">f4", count=npix).astype(np.float64)
    return nside, data


def ang2pix_ring(nside, theta, phi):
    z = np.cos(theta)
    za = np.abs(z)
    tt = np.mod(phi, 2.0 * np.pi) / (np.pi / 2.0)
    npix = 12 * nside * nside
    ncap = 2 * nside * (nside - 1)
    pix = np.zeros(theta.shape, dtype=np.int64)

    eq = za <= 2.0 / 3.0
    temp1 = nside * (0.5 + tt)
    temp2 = nside * z * 0.75
    jp = (temp1 - temp2).astype(np.int64)
    jm = (temp1 + temp2).astype(np.int64)
    ir = nside + 1 + jp - jm
    kshift = 1 - (ir & 1)
    ip = (jp + jm - nside + kshift + 1) // 2
    ip = np.mod(ip, 4 * nside)
    pix_eq = ncap + (ir - 1) * 4 * nside + ip

    tp = tt - tt.astype(np.int64)
    tmp = nside * np.sqrt(3.0 * (1.0 - za))
    jp2 = (tp * tmp).astype(np.int64)
    jm2 = ((1.0 - tp) * tmp).astype(np.int64)
    ir2 = jp2 + jm2 + 1
    ip2 = (tt * ir2).astype(np.int64)
    ip2 = np.mod(ip2, 4 * ir2)
    pix_n = 2 * ir2 * (ir2 - 1) + ip2
    pix_s = npix - 2 * ir2 * (ir2 + 1) + ip2

    pix = np.where(eq, pix_eq, np.where(z > 0, pix_n, pix_s))
    return pix


def main():
    src, dst = sys.argv[1], sys.argv[2]
    nside, sky = read_healpix_ring(src)
    bad = sky < -1e20
    assert not bad.any(), "unexpected bad pixels"

    cell = 2.0
    offsets = (np.arange(SUBSAMPLES) + 0.5) / SUBSAMPLES * cell  # inside the cell
    grid = np.zeros((ROWS, COLUMNS), dtype=np.float64)
    for r in range(ROWS):
        b0 = -90.0 + r * cell
        for c in range(COLUMNS):
            l0 = c * cell
            ls = np.add.outer(np.zeros(SUBSAMPLES), l0 + offsets).ravel()
            bs = np.add.outer(b0 + offsets, np.zeros(SUBSAMPLES)).ravel()
            theta = np.radians(90.0 - bs)
            phi = np.radians(ls)
            grid[r, c] = sky[ang2pix_ring(nside, theta, phi)].mean()

    assert (grid > 0).all(), "non-positive brightness temperature"
    stored = np.round(np.log10(grid) * SCALE).astype(np.int64)
    assert stored.max() < 65536 and stored.min() >= 0
    with open(dst, "wb") as out:
        out.write(struct.pack("<HHH", COLUMNS, ROWS, SCALE))
        out.write(stored.astype("<u2").tobytes())

    print("cells", ROWS * COLUMNS, "min K", grid.min(), "max K", grid.max())
    # Sanity points (galactic l, b -> K at 408 MHz)
    def at(l, b):
        c = int(l // cell) % COLUMNS
        r = int((b + 90.0) // cell)
        return grid[r, c]
    print("Galactic Centre (0, 0):", at(0.5, 0.5))
    print("Cygnus (80, 0):", at(80.5, 0.5))
    print("North galactic pole (0, 89):", at(0.5, 89.0))
    print("South galactic pole (0, -89):", at(0.5, -89.0))


if __name__ == "__main__":
    main()
