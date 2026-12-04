270c working notes (session 2, 2026-12-04 10:25)
- Session 1 (06:27-07:04) built mode 0/1/2 with an ISOTROPIC footprint (cell/(t vpa)) and ran play,j0,grain0,fade,fadewide,play2 at
  town + forest_eye 16 deg (Screenshots/270c/grain270c.txt, run 2026-12-04_070011). It died before HANDOFF.
  town: grain0 removes 49 % mean|dL| (48 % d2, rel5 -22 %); fade -3 %, fadewide +7 %; play2 floor -2 %. forest_eye: grain0 +7 %, fade +4 %, floor +2 %.
  near crop |dRGB| vs play: fade 0.87 / 2.15 vs floor 0.66 / 2.15 (town / forest). Memory end: peak 2,441.9 MB, GPU refused 117.
- Heat sheet: the town flicker band is ground 13-25 m at a grazing angle: ~2 px wide, <0.3 px tall. Isotropic fade never reached it.
- Session 2: footprint = cell x |n.d| / (t vpa) (short screen axis); mode 1 also fades task 226's vary with the 1-voxel keep;
  mode 2 no longer touches vary; arms alb0 / vary0 split grain0. Launch waits on the owner pause from 10:27.
