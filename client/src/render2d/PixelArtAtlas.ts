// Pre-baked dark-fantasy 2D pixel-art sprite atlas (zero external image dependencies).
// Every sprite is rasterized once onto offscreen canvases with crisp nearest-neighbor scaling,
// horizontal-mirror variants, and silhouette-preserving white hit-flash overlays.

export interface SpritePair {
  right: HTMLCanvasElement;
  left: HTMLCanvasElement;
  flashRight: HTMLCanvasElement;
  flashLeft: HTMLCanvasElement;
}

export interface AnimatedSprite {
  frames: SpritePair[];
  anchorX: number; // pixel offset from left of canvas
  anchorY: number; // pixel offset from top of canvas (feet/base)
}

function bakePixelSprite(
  rows: string[],
  palette: Record<string, string>,
  pixelSize = 2
): HTMLCanvasElement {
  const h = rows.length;
  const w = rows[0]?.length ?? 0;
  const canvas = document.createElement("canvas");
  canvas.width = w * pixelSize;
  canvas.height = h * pixelSize;
  const ctx = canvas.getContext("2d")!;
  ctx.imageSmoothingEnabled = false;

  for (let y = 0; y < h; y++) {
    const row = rows[y];
    for (let x = 0; x < row.length; x++) {
      const ch = row[x];
      if (ch === "." || ch === " ") continue;
      const col = palette[ch];
      if (!col) continue;
      ctx.fillStyle = col;
      ctx.fillRect(x * pixelSize, y * pixelSize, pixelSize, pixelSize);
    }
  }
  return canvas;
}

function bakeFlipped(src: HTMLCanvasElement): HTMLCanvasElement {
  const out = document.createElement("canvas");
  out.width = src.width;
  out.height = src.height;
  const ctx = out.getContext("2d")!;
  ctx.imageSmoothingEnabled = false;
  ctx.translate(src.width, 0);
  ctx.scale(-1, 1);
  ctx.drawImage(src, 0, 0);
  return out;
}

function bakeWhiteFlash(src: HTMLCanvasElement): HTMLCanvasElement {
  const out = document.createElement("canvas");
  out.width = src.width;
  out.height = src.height;
  const ctx = out.getContext("2d")!;
  ctx.imageSmoothingEnabled = false;
  ctx.drawImage(src, 0, 0);
  ctx.globalCompositeOperation = "source-in";
  ctx.fillStyle = "#ffffff";
  ctx.fillRect(0, 0, out.width, out.height);
  return out;
}

function makePair(rows: string[], palette: Record<string, string>, px = 2): SpritePair {
  const right = bakePixelSprite(rows, palette, px);
  const left = bakeFlipped(right);
  const flashRight = bakeWhiteFlash(right);
  const flashLeft = bakeWhiteFlash(left);
  return { right, left, flashRight, flashLeft };
}

function makeAnim(
  frameRows: string[][],
  palette: Record<string, string>,
  px = 2,
  anchorYFromBottom = 1
): AnimatedSprite {
  const frames = frameRows.map((r) => makePair(r, palette, px));
  const first = frames[0].right;
  return {
    frames,
    anchorX: Math.floor(first.width / 2),
    anchorY: first.height - anchorYFromBottom * px,
  };
}

const OUTLINE = "#0b0e14";

export class PixelArtAtlas {
  private readonly entities = new Map<string, AnimatedSprite>();
  private readonly gear = new Map<string, SpritePair>();
  private readonly items = new Map<string, HTMLCanvasElement>();
  private readonly props = new Map<string, HTMLCanvasElement[]>();

  constructor() {
    this.bakeEntities();
    this.bakeGear();
    this.bakeItems();
    this.bakeProps();
    this.loadCustomPngPack();
  }

  private rasterizeImage(img: HTMLImageElement, targetW: number, targetH: number): HTMLCanvasElement {
    const out = document.createElement("canvas");
    out.width = targetW;
    out.height = targetH;
    const ctx = out.getContext("2d")!;
    ctx.imageSmoothingEnabled = false;
    // 1:1 exact pixel transfer when PNG already matches target sprite size (zero scaling artifacts!)
    if (img.naturalWidth === targetW && img.naturalHeight === targetH) {
      ctx.drawImage(img, 0, 0);
      return out;
    }
    const scale = Math.min(targetW / img.width, targetH / img.height);
    const dw = Math.max(1, Math.round(img.width * scale));
    const dh = Math.max(1, Math.round(img.height * scale));
    const dx = Math.round((targetW - dw) / 2);
    const dy = targetH - dh; // align feet/base cleanly to bottom edge
    ctx.drawImage(img, dx, dy, dw, dh);
    return out;
  }

  private loadOptionalImage(url: string, onLoad: (img: HTMLImageElement) => void): void {
    const img = new Image();
    img.crossOrigin = "anonymous";
    img.onload = () => {
      if (img.naturalWidth > 0 && img.naturalHeight > 0) onLoad(img);
    };
    // Silently keep procedural pixel sprite fallback when PNG is not present
    img.onerror = () => {};
    img.src = url;
  }

  private loadCustomPngPack(): void {
    if (typeof window === "undefined" || typeof Image === "undefined") return;

    const entitySpecs: { key: string; w: number; h: number }[] = [
      { key: "human", w: 32, h: 32 },
      { key: "goblin", w: 32, h: 32 },
      { key: "goblin_ally", w: 32, h: 32 },
      { key: "hobgoblin", w: 38, h: 38 },
      { key: "ogre_warlord", w: 48, h: 48 },
      { key: "slime", w: 28, h: 28 },
      { key: "predator_slime", w: 32, h: 32 },
      { key: "demon_slime", w: 38, h: 38 },
      { key: "dhampir", w: 32, h: 32 },
      { key: "blood_noble", w: 34, h: 34 },
      { key: "vampire_spawn", w: 32, h: 32 },
      { key: "vampire", w: 36, h: 36 },
      { key: "lesser_undead", w: 32, h: 32 },
      { key: "skeleton", w: 34, h: 34 },
      { key: "bone_mage", w: 36, h: 36 },
      { key: "lich", w: 38, h: 38 },
      { key: "dragon", w: 64, h: 48 },
    ];
    for (const sp of entitySpecs) {
      this.loadOptionalImage(`/sprites/entities/${sp.key}.png`, (img) => {
        const right = this.rasterizeImage(img, sp.w, sp.h);
        const left = bakeFlipped(right);
        const flashRight = bakeWhiteFlash(right);
        const flashLeft = bakeWhiteFlash(left);
        this.entities.set(sp.key, {
          frames: [{ right, left, flashRight, flashLeft }],
          anchorX: Math.floor(sp.w / 2),
          anchorY: sp.h - 3,
        });
      });
    }

    const propSpecs: { file: string; key: string; frameIdx: number; w: number; h: number }[] = [
      { file: "tree_pine", key: "tree", frameIdx: 0, w: 36, h: 44 },
      { file: "tree_oak", key: "tree", frameIdx: 1, w: 38, h: 42 },
      { file: "boulder", key: "boulder", frameIdx: 0, w: 32, h: 28 },
      { file: "campfire", key: "campfire", frameIdx: 0, w: 30, h: 30 },
      { file: "claim_totem", key: "claim_totem", frameIdx: 0, w: 30, h: 38 },
      { file: "gold_vein", key: "gold_vein", frameIdx: 0, w: 32, h: 32 },
    ];
    for (const pr of propSpecs) {
      this.loadOptionalImage(`/sprites/props/${pr.file}.png`, (img) => {
        const baked = this.rasterizeImage(img, pr.w, pr.h);
        if (pr.file === "campfire") {
          this.props.set("campfire", [baked]);
          return;
        }
        const cur = this.props.get(pr.key);
        if (cur && pr.frameIdx < cur.length) {
          cur[pr.frameIdx] = baked;
        } else {
          this.props.set(pr.key, [baked]);
        }
      });
    }

    const itemSpecs: { key: string; w: number; h: number }[] = [
      { key: "meat", w: 24, h: 24 },
      { key: "anima_orb", w: 24, h: 24 },
      { key: "memory_shard", w: 24, h: 24 },
      { key: "loot_bag", w: 24, h: 24 },
      { key: "follower_corpse", w: 24, h: 24 },
    ];
    for (const it of itemSpecs) {
      this.loadOptionalImage(`/sprites/items/${it.key}.png`, (img) => {
        this.items.set(it.key, this.rasterizeImage(img, it.w, it.h));
      });
    }

    const gearSpecs: { key: string; w: number; h: number }[] = [
      { key: "stone_blade", w: 20, h: 28 },
      { key: "iron_sword", w: 20, h: 28 },
      { key: "siege_hammer", w: 24, h: 30 },
      { key: "iron_plate", w: 24, h: 20 },
    ];
    for (const g of gearSpecs) {
      this.loadOptionalImage(`/sprites/gear/${g.key}.png`, (img) => {
        const right = this.rasterizeImage(img, g.w, g.h);
        const left = bakeFlipped(right);
        const flashRight = bakeWhiteFlash(right);
        const flashLeft = bakeWhiteFlash(left);
        this.gear.set(g.key, { right, left, flashRight, flashLeft });
      });
    }
  }

  public getEntitySprite(key: string): AnimatedSprite {
    return this.entities.get(key) ?? this.entities.get("human")!;
  }

  public getGearSprite(itemId: string): SpritePair | null {
    return this.gear.get(itemId) ?? null;
  }

  public getItemSprite(itemKey: string): HTMLCanvasElement | null {
    return this.items.get(itemKey) ?? null;
  }

  public getPropFrames(propKey: string): HTMLCanvasElement[] | null {
    return this.props.get(propKey) ?? null;
  }

  private bakeEntities(): void {
    // --- HUMAN (14x18 @ 2px = 28x36) ---
    const humanPal = {
      o: OUTLINE,
      h: "#4e3422", H: "#724e35", // hair/hood
      s: "#e6b89c", S: "#c49276", // skin
      e: "#1a1f28",               // eyes
      t: "#356294", T: "#4f86c2", d: "#234366", // slate-blue tunic
      c: "#253447",               // cloak trim
      g: "#c9973e",               // belt buckle
      b: "#5b3b24",               // leather belt/boots
      p: "#2f3947",               // trousers
    };
    const humanIdle = [
      "....oooooo....",
      "...oHHHHHho...",
      "..oHhhhhhhho..",
      "..ohSSSSSSho..",
      "..oSssssssSo..",
      "..oSsessseSo..",
      "..oSssssssSo..",
      "...oSSssSSo...",
      "..oocTTTTcoo..",
      ".occTTTTTTcco.",
      ".octTttttTtco.",
      ".octtTTTTttco.",
      "..obbbbbbgbo..",
      "..odTTTTTTdo..",
      "...opppppo....",
      "...op.oo.po...",
      "...ob.oo.bo...",
      "...oo....oo...",
    ];
    const humanWalk = [
      "....oooooo....",
      "...oHHHHHho...",
      "..oHhhhhhhho..",
      "..ohSSSSSSho..",
      "..oSssssssSo..",
      "..oSsessseSo..",
      "..oSssssssSo..",
      "...oSSssSSo...",
      "..oocTTTTcoo..",
      ".occTTTTTTcco.",
      ".octTttttTtco.",
      ".octtTTTTttco.",
      "..obbbbbbgbo..",
      "..odTTTTTTdo..",
      "...opppppo....",
      "..opo..opo....",
      "..obo...obo...",
      "..oo.....oo...",
    ];
    this.entities.set("human", makeAnim([humanIdle, humanWalk], humanPal, 2, 1));

    // --- GOBLIN (14x14 @ 2px = 28x28) + ALLY BLUE TUNIC ---
    const gobBase = {
      o: OUTLINE,
      g: "#5c9e47", G: "#78bd5c", d: "#3f7030",
      e: "#ffe14d", r: "#d63b30",
      l: "#6e4c30", L: "#8f6542",
      f: "#4a3320",
    };
    const gobIdle = [
      "..o........o..",
      ".oGo.oooo.oGo.",
      ".ogooGGGGooGo.",
      "..oGGGGGGGGgo.",
      "..ogGeggegggo.",
      "..oggGddGgggo.",
      "...ogggggggo..",
      "..oLLllllLLo..",
      "..olLllllLlo..",
      "..odlllllldo..",
      "...olllfllo...",
      "...oG.oo.Go...",
      "...of.oo.fo...",
      "...oo....oo...",
    ];
    const gobWalk = [
      "..o........o..",
      ".oGo.oooo.oGo.",
      ".ogooGGGGooGo.",
      "..oGGGGGGGGgo.",
      "..ogGeggegggo.",
      "..oggGddGgggo.",
      "...ogggggggo..",
      "..oLLllllLLo..",
      "..olLllllLlo..",
      "..odlllllldo..",
      "...olllfllo...",
      "..oGo..oGo....",
      "..ofo...ofo...",
      "..oo.....oo...",
    ];
    this.entities.set("goblin", makeAnim([gobIdle, gobWalk], gobBase, 2, 1));
    this.entities.set(
      "goblin_ally",
      makeAnim([gobIdle, gobWalk], { ...gobBase, l: "#2b6194", L: "#4888c4" }, 2, 1)
    );

    // --- HOBGOBLIN (16x18 @ 2px = 32x36) ---
    const hobPal = {
      o: OUTLINE,
      r: "#a8382c", R: "#cc4e3e", d: "#6e221a",
      i: "#6c7685", I: "#9aa5b5",
      t: "#f2eadf", e: "#ffd166",
      a: "#473124", A: "#6b4c37",
      g: "#c9973e",
    };
    const hobIdle = [
      ".oo...oooo...oo.",
      "oIio.oIIIIo.oiIo",
      ".oIo.oRrrrIo.oIo",
      "..oo.orRRrro.oo.",
      "...oRrrrrrrRo...",
      "...orReeerRro...",
      "...oRrtRRtrRo...",
      "..oIIdddddIIo...",
      ".oIIiAAAAAAiIIo.",
      ".oiIAAaaaaAAiIo.",
      ".orRAAaaaaAARro.",
      "..oRAAggggAARo..",
      "..oAAaaaaaaAAo..",
      "...oAAaaaaAAo...",
      "...oaa.oo.aao...",
      "...oii.oo.iio...",
      "...oII.oo.IIo...",
      "...ooo....ooo...",
    ];
    const hobWalk = [
      ".oo...oooo...oo.",
      "oIio.oIIIIo.oiIo",
      ".oIo.oRrrrIo.oIo",
      "..oo.orRRrro.oo.",
      "...oRrrrrrrRo...",
      "...orReeerRro...",
      "...oRrtRRtrRo...",
      "..oIIdddddIIo...",
      ".oIIiAAAAAAiIIo.",
      ".oiIAAaaaaAAiIo.",
      ".orRAAaaaaAARro.",
      "..oRAAggggAARo..",
      "..oAAaaaaaaAAo..",
      "...oAAaaaaAAo...",
      "..oaao..oaao....",
      "..oiio...oiio...",
      "..oIIo...oIIo...",
      "..ooo.....ooo...",
    ];
    this.entities.set("hobgoblin", makeAnim([hobIdle, hobWalk], hobPal, 2, 1));

    // --- OGRE WARLORD (22x24 @ 2px = 44x48) ---
    const ogrePal = {
      o: OUTLINE,
      r: "#6e231c", R: "#993428", d: "#40120e",
      h: "#ede1cc", H: "#c9b595",
      e: "#ff6e40", y: "#ffe082",
      i: "#4a5361", I: "#7d8899", s: "#2c333d",
      g: "#d4a24a",
      b: "#3b2314",
    };
    const ogreIdle = [
      "..oo..............oo..",
      ".ohHo...oooooo...oHho.",
      ".oHho..oRRRRRRo..ohHo.",
      "..oho.oRRrrrrRRo.oho..",
      "...oo.oRrrrrrrRo.oo...",
      ".....oRreyeeyerRo.....",
      ".....oRrrddddrrRo.....",
      ".....oRrhhhhhhrrRo....",
      "...oooIIddddddIIooo...",
      "..oIIIIIsiIIisIIIIIo..",
      ".oIIIisiIIIIIIisIIIIo.",
      ".oIisIisIIIIIIsiIsIIo.",
      ".oRRisIisggggsiIsIRRo.",
      ".oRrrisIsIIIIsIsirRro.",
      ".oRrrIsIisIIsiIsIRrro.",
      "..oRrrsIIIIIIIIsrrRo..",
      "...oobsIIIIIIIIsboo...",
      "...obbbIsiiiiIsbbbo...",
      "...obbbsIs..sIsbbbo...",
      "...obbbo.o..o.obbbo...",
      "...oIIio.o..o.oiIIo...",
      "...oIIio......oiIIo...",
      "...oIIIo......oIIIo...",
      "...ooooo......ooooo...",
    ];
    const ogreWalk = [
      "..oo..............oo..",
      ".ohHo...oooooo...oHho.",
      ".oHho..oRRRRRRo..ohHo.",
      "..oho.oRRrrrrRRo.oho..",
      "...oo.oRrrrrrrRo.oo...",
      ".....oRreyeeyerRo.....",
      ".....oRrrddddrrRo.....",
      ".....oRrhhhhhhrrRo....",
      "...oooIIddddddIIooo...",
      "..oIIIIIsiIIisIIIIIo..",
      ".oIIIisiIIIIIIisIIIIo.",
      ".oIisIisIIIIIIsiIsIIo.",
      ".oRRisIisggggsiIsIRRo.",
      ".oRrrisIsIIIIsIsirRro.",
      ".oRrrIsIisIIsiIsIRrro.",
      "..oRrrsIIIIIIIIsrrRo..",
      "...oobsIIIIIIIIsboo...",
      "...obbbIsiiiiIsbbbo...",
      "..obbbo.o....o.obbbo..",
      "..oIIio........oiIIo..",
      "..oIIio........oiIIo..",
      ".oIIIo..........oIIIo.",
      ".ooooo..........ooooo.",
      "......................",
    ];
    this.entities.set("ogre_warlord", makeAnim([ogreIdle, ogreWalk], ogrePal, 2, 1));

    // --- SLIMES ---
    const slimeRows = [
      "....oooooo....",
      "..ooBBBBBBoo..",
      ".oBHHBBBBBBBo.",
      ".oBHwBBBBBBBo.",
      "oBBBBBBCCBBBBo",
      "oBBBeBCCCCeBBo",
      "oBBBBeCCCCeBBo",
      "oBBBBBBBBBBBBo",
      "odBBBBBBBBBBdo",
      ".oddddddddddo.",
      "..oooooooooo..",
    ];
    const slimeSquish = [
      "..............",
      "...oooooooo...",
      ".ooBBBBBBBBoo.",
      "oBHHBBBBBBBBBo",
      "oBHwBBBBBBBBBo",
      "oBBBBeCCCCeBBo",
      "oBBBBCCCCCCBBo",
      "odBBBBBBBBBBdo",
      "oddddddddddddo",
      ".oooooooooooo.",
      "..............",
    ];
    this.entities.set(
      "slime",
      makeAnim([slimeRows, slimeSquish], {
        o: "#0d2b45", B: "#40c4ff", H: "#9ce6ff", w: "#ffffff", C: "#2094d1", e: "#081c2e", d: "#1b76ab",
      }, 2, 0)
    );
    this.entities.set(
      "predator_slime",
      makeAnim([slimeRows, slimeSquish], {
        o: "#071f33", B: "#009ee0", H: "#66dcff", w: "#e6fbff", C: "#006994", e: "#ffdf5d", d: "#005173",
      }, 2, 0)
    );
    const demonSlimeRows = [
      "..oo..oo..oo..",
      ".oGo.oGGo.oGo.",
      "..ooBBBBBBoo..",
      ".oBHHBBBBBBBo.",
      ".oBHwBBBBBBBo.",
      "oBBBBCCBBCCBB.",
      "oBBBeCCCCCCeBo",
      "oBBBBeCCCCeBBo",
      "oBBBBBCCCCBBBo",
      "odBBBBBBBBBBdo",
      ".oddddddddddo.",
      "..oooooooooo..",
    ];
    const demonSlimeSquish = [
      "..............",
      "..oo..oo..oo..",
      ".oGooGGGGooGo.",
      "oBHHBBBBBBBBBo",
      "oBHwBBBBBBBBBo",
      "oBBBeCCCCCCeBo",
      "oBBBBCCCCCCBBo",
      "odBBBBBBBBBBdo",
      ".oddddddddddo.",
      "..oooooooooo..",
      "..............",
      "..............",
    ];
    this.entities.set(
      "demon_slime",
      makeAnim([demonSlimeRows, demonSlimeSquish], {
        o: "#18082b", B: "#7b2cbf", H: "#c77dff", w: "#00f5d4", C: "#4a1180", e: "#f0c674", d: "#360c5e", G: "#f0c674",
      }, 2, 0)
    );

    // --- VAMPIRE LINE (dhampir, blood_noble, vampire_spawn, vampire) ---
    const vampPal = {
      o: OUTLINE,
      h: "#140e19", H: "#2c1e36",
      s: "#efe2e6", S: "#cbb6bd",
      e: "#ff1e42", f: "#ffffff",
      c: "#2e0812", C: "#590d22",
      r: "#9d0208", R: "#d00028",
      g: "#f0c674",
    };
    const vampIdle = [
      "....oooooo....",
      "...oHhhhhho...",
      "..ohhhhhhhho..",
      "..ohSSSSSSho..",
      "..oSssssssSo..",
      "..oSsessseSo..",
      "..oSsfsfsfSo..",
      ".oCoSSssSSoCo.",
      ".oCCorggroCCo.",
      "oCCorRRRRroCCo",
      "oCcorRrrRrocCo",
      "oCcorRrrRrocCo",
      "oCcorRRRRrocCo",
      "oCcorrrgrrocCo",
      "occocccccocco.",
      ".oco.occo.oco.",
      ".oo..o..o..oo.",
    ];
    const vampGlide = [
      "....oooooo....",
      "...oHhhhhho...",
      "..ohhhhhhhho..",
      "..ohSSSSSSho..",
      "..oSssssssSo..",
      "..oSsessseSo..",
      "..oSsfsfsfSo..",
      ".oCoSSssSSoCo.",
      ".oCCorggroCCo.",
      "oCCorRRRRroCCo",
      "oCcorRrrRrocCo",
      "oCcorRrrRrocCo",
      "oCCorRRRRroCCo",
      "oCcorrrgrrocCo",
      ".ccocccccocc..",
      "..oo.occo.oo..",
      ".....o..o.....",
    ];
    this.entities.set("vampire", makeAnim([vampIdle, vampGlide], vampPal, 2, 1));
    this.entities.set(
      "blood_noble",
      makeAnim([vampIdle, vampGlide], { ...vampPal, r: "#800f2f", R: "#a81b43", c: "#3b0a18" }, 2, 1)
    );
    this.entities.set(
      "dhampir",
      makeAnim([vampIdle, vampGlide], { ...vampPal, r: "#4d1221", R: "#6e1c31", c: "#1d1521", C: "#3a1b2b" }, 2, 1)
    );
    this.entities.set(
      "vampire_spawn",
      makeAnim([vampIdle, vampGlide], { ...vampPal, r: "#5e0914", R: "#7c111f", g: "#8b949e" }, 2, 1)
    );

    // --- UNDEAD / LICH LINE ---
    const skelPal = {
      o: OUTLINE,
      b: "#dce4ec", B: "#b2bec9",
      e: "#00f5d4",
      a: "#2f3640", A: "#525c6b",
      r: "#3c1f6e", R: "#6035ab",
      g: "#f0c674",
      c: "#191529",
    };
    const skelIdle = [
      "....oooooo....",
      "...oBBBBbbo...",
      "..oBbbbbbbbo..",
      "..oBbbbbbBbo..",
      "..oBbeBBebBo..",
      "..oBBbBBbBBo..",
      "...oboboboo...",
      "..oAAAaaAAAo..",
      ".oAAaabbaaAAo.",
      ".oAAabbbbaAAo.",
      "..oaabbbbaao..",
      "..oAAAaaAAAo..",
      "...oaaaaaaao..",
      "...oa.oo.ao...",
      "...oA.oo.Ao...",
      "...oo....oo...",
    ];
    const skelWalk = [
      "....oooooo....",
      "...oBBBBbbo...",
      "..oBbbbbbbbo..",
      "..oBbbbbbBbo..",
      "..oBbeBBebBo..",
      "..oBBbBBbBBo..",
      "...oboboboo...",
      "..oAAAaaAAAo..",
      ".oAAaabbaaAAo.",
      ".oAAabbbbaAAo.",
      "..oaabbbbaao..",
      "..oAAAaaAAAo..",
      "...oaaaaaaao..",
      "..oao..oao....",
      "..oAo...oAo...",
      "..oo.....oo...",
    ];
    this.entities.set("skeleton", makeAnim([skelIdle, skelWalk], skelPal, 2, 1));
    this.entities.set(
      "lesser_undead",
      makeAnim([skelIdle, skelWalk], { ...skelPal, e: "#72efdd", A: "#3a404c", a: "#232730" }, 2, 1)
    );

    const lichIdle = [
      "..oo..oo..oo..",
      "..ogooGGooGo..",
      "..oGGGGGGGGgo.",
      "...oBBBBbbo...",
      "..oBbbbbbbbo..",
      "..oBbeBBebBo..",
      "..oBBbBBbBBo..",
      "...oboboboo...",
      "..ocrReeRrco..",
      ".occRReeRRcco.",
      ".occrReeRrcco.",
      ".occcReeRccco.",
      ".occcReeRccco.",
      ".occcRggRccco.",
      "..occRRRRcco..",
      "..ooccccccoo..",
      "...oo.oo.oo...",
    ];
    const lichHover = [
      "..oo..oo..oo..",
      "..ogooGGooGo..",
      "..oGGGGGGGGgo.",
      "...oBBBBbbo...",
      "..oBbbbbbbbo..",
      "..oBbeBBebBo..",
      "..oBBbBBbBBo..",
      "...oboboboo...",
      "..ocrReeRrco..",
      ".occRReeRRcco.",
      ".occrReeRrcco.",
      ".occcReeRccco.",
      ".occcRggRccco.",
      "..occRRRRcco..",
      "..ooccccccoo..",
      "...oo.oo.oo...",
      "..............",
    ];
    this.entities.set("lich", makeAnim([lichIdle, lichHover], skelPal, 2, 1));
    this.entities.set(
      "bone_mage",
      makeAnim(
        [lichIdle.slice(2), lichHover.slice(2)],
        { ...skelPal, e: "#00bbf9", r: "#2b214d", R: "#4c3585", g: "#00f5d4" },
        2,
        1
      )
    );

    // --- DRAGON (34x22 @ 2px = 68x44, 2-frame flapping wings!) ---
    const drakePal = {
      o: OUTLINE,
      r: "#a6221b", R: "#d4372d", d: "#6e1510",
      w: "#8a1c17", W: "#ba2d25",
      b: "#e8b45c", B: "#c9923d",
      h: "#f2e1c2",
      e: "#ffdf5d",
    };
    const drakeUp = [
      "oo............................oo..",
      "oWo..oo..................oo..oWo..",
      ".oWwoWwo...oo......oo...owWowWo...",
      "..oWWwwwo..oHo....oHo..owwwWWo....",
      "..owWWWwwo..oHo..oHo..owwWWWwo....",
      "...oWWWWwwo.orRRRRro.owwWWWWo.....",
      "...oRwwwwwo.oRrrrrRo.owwwwwRo.....",
      "....ooWWWwwooreyyeroowwWWWoo......",
      "......ooWWworRRRRRRrowWWoo........",
      "........oooorrRRRRrroooo..........",
      "...........orRbbbbRro.............",
      "..........oRRbBBBBbRRo............",
      "..........oRrbBBBBbrRo............",
      "..........oRRbBBBBbRRo............",
      "...........orRbbbbRro.............",
      "...........odrrBBrrdo.............",
      "............oRro.orRo.............",
      "............oho...oho.............",
      ".............oo...oo..............",
      "..............oRRRo...............",
      "...............odo................",
      "................o.................",
    ];
    const drakeDown = [
      "..................................",
      "...........oo......oo.............",
      "...........oHo....oHo.............",
      "............oHo..oHo..............",
      "............orRRRRro..............",
      "......ooo...oRrrrrRo...ooo........",
      "...oooWWWooooReyerRooooWWWooo.....",
      ".ooWWWWwwwoorRRRRRRroowwwWWWWoo...",
      "oWWWWwwwwwoorRbbbbRroowwwwwWWWWo..",
      "oWWWwwwwo..oRRbBBBBbRRo..owwwWWWo.",
      "oWWwwooo...oRrbBBBBbrRo...ooowWWo.",
      ".ooo.......oRRbBBBBbRRo.......ooo.",
      "...........orRbbbbRro.............",
      "...........odrrBBrrdo.............",
      "............oRro.orRo.............",
      "............oho...oho.............",
      ".............oo...oo..............",
      "..............oRRRo...............",
      "...............odo................",
      "................o.................",
      "..................................",
      "..................................",
    ];
    this.entities.set("dragon", makeAnim([drakeUp, drakeDown], drakePal, 2, 2));
  }

  private bakeGear(): void {
    // Stone Blade (8x14 @ 2px)
    this.gear.set(
      "stone_blade",
      makePair(
        [
          "...oo...",
          "..oSSo..",
          "..oSso..",
          "..oSso..",
          "..oSso..",
          "..oSso..",
          "..osdo..",
          "..osdo..",
          ".oGggGo.",
          ".oGGGGoo",
          "...obo..",
          "...obo..",
          "...ooo..",
        ],
        { o: OUTLINE, S: "#cfd6de", s: "#9aa5b4", d: "#6c7685", G: "#7c5838", g: "#573c24", b: "#3f2917" },
        2
      )
    );
    // Iron Sword (8x15 @ 2px)
    this.gear.set(
      "iron_sword",
      makePair(
        [
          "...oo...",
          "..oWWo..",
          "..oWio..",
          "..oWio..",
          "..oWio..",
          "..oWio..",
          "..oWio..",
          "..oWio..",
          "..oIio..",
          ".oGggGo.",
          "..oGGo..",
          "...obo..",
          "...obo..",
          "...oGo..",
          "...ooo..",
        ],
        { o: OUTLINE, W: "#f0f4f8", i: "#9cb0c7", I: "#64748b", G: "#f0c674", g: "#b08434", b: "#4e331f" },
        2
      )
    );
    // Siege Hammer (11x16 @ 2px)
    this.gear.set(
      "siege_hammer",
      makePair(
        [
          ".ooooooooo.",
          "oIIIIIIIIio",
          "oIHHhhhHIIo",
          "oIhhGGhhIIo",
          "oIiiiiiIIio",
          ".ooooboOoo.",
          "....obo....",
          "....obo....",
          "....oBo....",
          "....obo....",
          "....obo....",
          "....oBo....",
          "....obo....",
          "....oGo....",
          "....ooo....",
        ],
        {
          o: OUTLINE,
          I: "#7d8899", i: "#505966", H: "#cbd5e1", h: "#94a3b8",
          G: "#f0c674", b: "#5c3b20", B: "#85562e", O: "#3f4650",
        },
        2
      )
    );
    // Iron Plate chest/pauldron overlay (12x8 @ 2px)
    this.gear.set(
      "iron_plate",
      makePair(
        [
          "ooo..oo..ooo",
          "oIIooIIooIIo",
          "oIHIIHHIIHIo",
          ".oIiIGGiIio.",
          ".oIiiiiiiIo.",
          "..oiiiiioo..",
        ],
        { o: OUTLINE, I: "#9aa5b5", H: "#e2e8f0", i: "#64748b", G: "#f0c674" },
        2
      )
    );
  }

  private bakeItems(): void {
    this.items.set(
      "meat",
      bakePixelSprite(
        [
          "..oooooo..",
          ".oRRRRRro.",
          "oRRPPrrro.",
          "oRrrrRRoo.",
          "odrrrrrro.",
          ".odddddooo",
          "..oooooWWo",
          ".......ooo",
        ],
        { o: OUTLINE, R: "#d95b48", r: "#a63a2b", P: "#f09c8d", d: "#75261c", W: "#f2e5d5" },
        2
      )
    );
    this.items.set(
      "anima_orb",
      bakePixelSprite(
        [
          "...oo...",
          "..oWWo..",
          ".oWGGWo.",
          "oGYYYYGo",
          "oGYWWYGo",
          "oGGYYGGo",
          ".oGGGGoo",
          "..oooo..",
        ],
        { o: "#4a330a", G: "#e6a82e", Y: "#ffe066", W: "#fffce6" },
        2
      )
    );
    this.items.set(
      "memory_shard",
      bakePixelSprite(
        [
          "...oo...",
          "..oLLo..",
          ".oLWWLo.",
          "oLPWWPPo",
          "oLPPPPDo",
          ".oPPDDo.",
          "..oDDo..",
          "...oo...",
        ],
        { o: "#24113d", L: "#d2a8ff", W: "#f5e6ff", P: "#9e6cf5", D: "#6938c2" },
        2
      )
    );
    this.items.set(
      "loot_bag",
      bakePixelSprite(
        [
          "...oooo...",
          "..oLllLo..",
          "...oGGo...",
          "..oLLLLo..",
          ".oLLlLLlo.",
          "oLLLllLLlo",
          "oLllLLlllo",
          "odlllllldo",
          ".oddddddo.",
          "..oooooo..",
        ],
        { o: OUTLINE, L: "#a66d37", l: "#7d4f24", d: "#543316", G: "#f0c674" },
        2
      )
    );
    this.items.set(
      "follower_corpse",
      bakePixelSprite(
        [
          "...oooooo...",
          "..oWWWWWWo..",
          ".oWWwwwwWWo.",
          ".oWwoWwoWWo.",
          ".oWWwwwwWWo.",
          "..owwowoowo.",
          "oo.oooooo.oo",
          "oWo..oo..oWo",
          ".oooooooooo.",
        ],
        { o: OUTLINE, W: "#e6edf3", w: "#adb8c4" },
        2
      )
    );
  }

  private bakeProps(): void {
    // Pine Tree (16x20 @ 2px = 32x40)
    const tree1 = bakePixelSprite(
      [
        ".......oo.......",
        "......oLLo......",
        ".....oLllLo.....",
        "....oLLllLLo....",
        "...oLllmmllLo...",
        "....ommmmmmo....",
        "...oLLllllLLo...",
        "..oLLllmmllLLo..",
        ".oLllmmmmmmllLo.",
        "..ommmmmmmmmmo..",
        ".oLLllmmmmllLLo.",
        "oLllmmmmmmmmllLo",
        "ommmddddddmmmmmo",
        ".oodddBBdddoooo.",
        ".....oBbo.......",
        ".....oBbo.......",
        ".....oBdo.......",
        "....oBbbdo......",
        "....oooooo......",
      ],
      { o: OUTLINE, L: "#3e8049", l: "#2d6338", m: "#204a2b", d: "#14301c", B: "#6e472b", b: "#4f321e" },
      2
    );
    // Broad Oak Tree (16x19 @ 2px = 32x38)
    const tree2 = bakePixelSprite(
      [
        "....oooooooo....",
        "..ooLLLLLLLLoo..",
        ".oLLLLllLLllLLo.",
        "oLLLllLLllLLmmLo",
        "oLLlllmmllllmmLo",
        "oLllmmmmmmmmmmlo",
        "ollmmmmmddmmmmmo",
        "ommmmdddddddmmmo",
        ".odddddddddddddo",
        "..ooooodddooooo.",
        ".....oBBbdo.....",
        ".....oBbbdo.....",
        ".....oBbbdo.....",
        "....oBBbbddo....",
        "....oooooooo....",
      ],
      { o: OUTLINE, L: "#488f4c", l: "#346e3c", m: "#244f2c", d: "#18361e", B: "#784c2c", b: "#52331c" },
      2
    );
    this.props.set("tree", [tree1, tree2]);

    // Boulder (16x14 @ 2px = 32x28)
    this.props.set("boulder", [
      bakePixelSprite(
        [
          "....oooooooo....",
          "..ooHHHHHHhho...",
          ".oHHHhhhhhGGho..",
          "oHHhhMMMMhhhGho.",
          "oHhMMMMMMMMmmho.",
          "ohMMmmmmmmmmmdo.",
          "ommmdddddddmdo..",
          "oddddddddddddo..",
          ".oDDDDDDDDDDo...",
          "..oooooooooo....",
        ],
        { o: OUTLINE, H: "#b3bcc9", h: "#8b949e", M: "#6d7682", m: "#525966", d: "#3c424d", D: "#2a2f38", G: "#426b42" },
        2
      ),
    ]);

    // Campfire (3-frame animated, 14x14 @ 2px = 28x28)
    const firePal = {
      o: OUTLINE,
      s: "#6e7681", S: "#495059",
      l: "#5e381c", L: "#8a542b",
      r: "#d9480f", O: "#f77f00", y: "#ffdf5d", w: "#fff8d6",
    };
    const f1 = [
      "......oo......",
      ".....oOOo.....",
      "....oOyyOo....",
      "...orOywOor...",
      "...orOyyOro...",
      "..oooorroooo..",
      ".osSoLLLooSso.",
      "oSsoolLlloosSo",
      "oSsoLLooLLosSo",
      ".osSoooooosSo.",
      "..oSSSSSSSSo..",
      "...oooooooo...",
    ];
    const f2 = [
      ".....oo.......",
      "....oOOo..o...",
      "....oOyyooOo..",
      "...orOwwOoro..",
      "...orOyyOoro..",
      "..oooorroooo..",
      ".osSoLLLooSso.",
      "oSsoolLlloosSo",
      "oSsoLLooLLosSo",
      ".osSoooooosSo.",
      "..oSSSSSSSSo..",
      "...oooooooo...",
    ];
    const f3 = [
      ".......oo.....",
      "...o..oOOo....",
      "..oOooOyyOo...",
      "...orOywOoro..",
      "...orOyyOoro..",
      "..oooorroooo..",
      ".osSoLLLooSso.",
      "oSsoolLlloosSo",
      "oSsoLLooLLosSo",
      ".osSoooooosSo.",
      "..oSSSSSSSSo..",
      "...oooooooo...",
    ];
    this.props.set("campfire", [
      bakePixelSprite(f1, firePal, 2),
      bakePixelSprite(f2, firePal, 2),
      bakePixelSprite(f3, firePal, 2),
    ]);

    // Claim Totem (14x18 @ 2px = 28x36)
    this.props.set("claim_totem", [
      bakePixelSprite(
        [
          "....oooooo....",
          "...oGGGGggo...",
          "..oGWWWWGGgo..",
          "...oGEEEEgo...",
          "...oSSSSSSo...",
          "..oSSssssSSo..",
          "..oSsEEEEsSo..",
          "..oSssssssSo..",
          "..oSsEGGEsSo..",
          "..oSssssssSo..",
          "..oSsdEEdsSo..",
          ".oSSssssssSSo.",
          ".oSSddddddSSo.",
          ".oooooooooooo.",
        ],
        {
          o: OUTLINE,
          G: "#7ee787", g: "#3fb950", E: "#56d364", W: "#d4ffe0",
          S: "#586069", s: "#3a4048", d: "#21262d",
        },
        2
      ),
    ]);

    // Gold Vein (16x16 @ 2px = 32x32)
    this.props.set("gold_vein", [
      bakePixelSprite(
        [
          "oooooooooooooooo",
          "oDDDDDDDDDDDDDDo",
          "oDDMMYYMMDDMMddo",
          "oDMYWWYMDMMdMddo",
          "oDMMYYMMMYGmdmdo",
          "oDdMMMMMYWWYmmDo",
          "oDdMGGmMYYGGmdDo",
          "oDMYWWYmMMmmmdDo",
          "oDDMYYMmdMGGmdDo",
          "oDDddddmdYWWYdDo",
          "oDddMMddddYYddDo",
          "oDDDDdddddMMddDo",
          "oDDDDDDDDDDDDDDo",
          "oSSSSSSSSSSSSSSo",
          "oSSssssssssssSSo",
          "oooooooooooooooo",
        ],
        {
          o: OUTLINE,
          D: "#1e232a", d: "#2b313a", M: "#3f4652", S: "#313742", s: "#1b1f26",
          G: "#d49b2a", Y: "#ffdf5d", W: "#fff8c4",
        },
        2
      ),
    ]);
  }
}
