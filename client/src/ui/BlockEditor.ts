import {
  ACTION_CATALOG,
  ActionKind,
  BLOCK_PALETTE,
  BlockGraph,
  BlockRule,
  CONDITION_CATALOG,
  ConditionKind,
  createCaravanCourierGraph,
  createCrafterShopGraph,
  createDeepMinerGraph,
  createDefaultHarvesterGraph,
  createEmpireLieutenantGraph,
  createKiterGraph,
  createLawGuardGraph,
  createMerchantShopGraph,
  graphRequiresBuildModule,
  isEventCondition,
  makeRuleId,
  transpileBlockGraphToLua,
} from "./blockTranspiler";

export interface BlockEditorCallbacks {
  onUploadBlocks: (lua: string, blockGraphJson: string, requiresBuild: boolean) => void;
  onEjectToLua: (lua: string) => void;
}

export class BlockEditor {
  private readonly root: HTMLElement;
  private readonly callbacks: BlockEditorCallbacks;
  private graph: BlockGraph = createDefaultHarvesterGraph();
  private showPreview = false;
  private dragRuleIdx: number | null = null;
  private dragPaletteIdx: number | null = null;

  constructor(root: HTMLElement, callbacks: BlockEditorCallbacks) {
    this.root = root;
    this.callbacks = callbacks;
    this.render();
  }

  public loadFromJson(json?: string): void {
    if (!json) {
      this.graph = createDefaultHarvesterGraph();
      this.render();
      return;
    }
    try {
      const parsed = JSON.parse(json) as BlockGraph;
      if (parsed && parsed.version === 1 && Array.isArray(parsed.rules)) {
        this.graph = parsed;
        this.render();
        return;
      }
    } catch {
      // Fallback to default graph if invalid JSON
    }
    this.graph = createDefaultHarvesterGraph();
    this.render();
  }

  public getGeneratedLua(): string {
    return transpileBlockGraphToLua(this.graph);
  }

  public getGraphJson(): string {
    return JSON.stringify(this.graph);
  }

  private addFromPalette(paletteIdx: number, insertAt?: number): void {
    const tpl = BLOCK_PALETTE[paletteIdx];
    if (!tpl) return;
    const rule: BlockRule = { id: makeRuleId(), ...tpl.rule };
    if (insertAt !== undefined && insertAt >= 0 && insertAt <= this.graph.rules.length) {
      this.graph.rules.splice(insertAt, 0, rule);
    } else {
      this.graph.rules.push(rule);
    }
    this.render();
  }

  private moveRule(fromIdx: number, toIdx: number): void {
    if (fromIdx === toIdx || fromIdx < 0 || toIdx < 0) return;
    if (fromIdx >= this.graph.rules.length || toIdx >= this.graph.rules.length) return;
    const [moved] = this.graph.rules.splice(fromIdx, 1);
    this.graph.rules.splice(toIdx, 0, moved);
    this.render();
  }

  private render(): void {
    const generatedLua = transpileBlockGraphToLua(this.graph);

    this.root.innerHTML = `
      <div class="btn-row">
        <span style="color:#8b949e">Templates:</span>
        <button data-tpl="harvester">Harvester</button>
        <button data-tpl="kiter">Kiter</button>
        <button data-tpl="empire">Empire Lt.</button>
        <button data-tpl="guard">Law Guard</button>
        <button data-tpl="merchant">Shopkeeper</button>
        <button data-tpl="courier">Caravan</button>
        <button data-tpl="crafter">Crafter</button>
        <button data-tpl="miner">Deep Miner</button>
        <button data-tpl="clear" class="danger">Clear</button>
      </div>
      <div class="block-palette" id="blk-palette">
        ${BLOCK_PALETTE.map(
          (p, idx) =>
            `<button class="palette-chip cat-${p.category.toLowerCase()}" draggable="true" data-pidx="${idx}" title="Click or drag into rule stack">+ ${p.name}</button>`
        ).join("")}
      </div>
      <div class="block-stack" id="blk-stack">
        ${
          this.graph.rules.length === 0
            ? '<div class="muted" style="padding:12px;text-align:center;">Drag or click blocks above to build follower logic (Top = Highest Priority)</div>'
            : this.graph.rules.map((r, i) => this.renderRuleCard(r, i)).join("")
        }
      </div>
      <div class="btn-row">
        <button id="btn-compile-blocks" class="primary">Compile Blocks &amp; Upload</button>
        <button id="btn-toggle-lua-preview">${this.showPreview ? "Hide" : "View"} Generated Lua</button>
        <button id="btn-eject-lua">Eject to Lua -&gt;</button>
      </div>
      ${
        this.showPreview
          ? `<pre class="lua-preview">${this.escapeHtml(generatedLua)}</pre>`
          : ""
      }
    `;

    this.bindEvents();
  }

  private renderRuleCard(rule: BlockRule, idx: number): string {
    const condMeta = CONDITION_CATALOG.find((c) => c.kind === rule.condition) ?? CONDITION_CATALOG[0];
    const condOpts = CONDITION_CATALOG.map(
      (c) => `<option value="${c.kind}" ${c.kind === rule.condition ? "selected" : ""}>${c.label}</option>`
    ).join("");
    const actOpts = ACTION_CATALOG.map(
      (a) => `<option value="${a.kind}" ${a.kind === rule.action ? "selected" : ""}>${a.label}</option>`
    ).join("");

    return `
      <div class="block-card" draggable="true" data-ridx="${idx}" style="border-left-color:${condMeta.color}">
        <div class="block-card-row">
          <span class="drag-handle" title="Drag to reorder priority">⠿ #${idx + 1}</span>
          <span class="kw-if">${isEventCondition(rule.condition) ? "WHEN" : "IF"}</span>
          <select class="blk-cond" data-ridx="${idx}">${condOpts}</select>
          ${
            condMeta.hasValue
              ? `<input type="number" class="blk-val" data-ridx="${idx}" value="${rule.value}" step="1" min="0" max="999" /> <span class="blk-unit">${condMeta.unit}</span>`
              : ""
          }
          <span class="blk-card-actions">
            <button class="mini-btn" data-up="${idx}" title="Move up">↑</button>
            <button class="mini-btn" data-down="${idx}" title="Move down">↓</button>
            <button class="mini-btn danger" data-del="${idx}" title="Delete rule">×</button>
          </span>
        </div>
        <div class="block-card-row">
          <span class="kw-do">DO</span>
          <select class="blk-act" data-ridx="${idx}" style="flex:1">${actOpts}</select>
          <input type="text" class="blk-say" data-ridx="${idx}" placeholder="Say..." value="${this.escapeAttr(rule.say ?? "")}" maxlength="32" />
        </div>
      </div>
    `;
  }

  private bindEvents(): void {
    // Template buttons
    this.root.querySelectorAll<HTMLButtonElement>("button[data-tpl]").forEach((btn) => {
      btn.onclick = () => {
        const t = btn.dataset.tpl;
        if (t === "harvester") this.graph = createDefaultHarvesterGraph();
        else if (t === "kiter") this.graph = createKiterGraph();
        else if (t === "empire") this.graph = createEmpireLieutenantGraph();
        else if (t === "guard") this.graph = createLawGuardGraph();
        else if (t === "merchant") this.graph = createMerchantShopGraph();
        else if (t === "courier") this.graph = createCaravanCourierGraph();
        else if (t === "crafter") this.graph = createCrafterShopGraph();
        else if (t === "miner") this.graph = createDeepMinerGraph();
        else if (t === "clear") this.graph = { version: 1, rules: [] };
        this.render();
      };
    });

    // Palette click + drag start
    this.root.querySelectorAll<HTMLButtonElement>(".palette-chip").forEach((chip) => {
      const pidx = Number(chip.dataset.pidx);
      chip.onclick = () => this.addFromPalette(pidx);
      chip.ondragstart = (e) => {
        this.dragPaletteIdx = pidx;
        this.dragRuleIdx = null;
        e.dataTransfer?.setData("text/plain", `palette:${pidx}`);
      };
    });

    // Stack container drop (append to end if dropped on empty space)
    const stackEl = this.root.querySelector<HTMLElement>("#blk-stack");
    if (stackEl) {
      stackEl.ondragover = (e) => e.preventDefault();
      stackEl.ondrop = (e) => {
        e.preventDefault();
        if (this.dragPaletteIdx !== null) {
          this.addFromPalette(this.dragPaletteIdx);
          this.dragPaletteIdx = null;
        }
      };
    }

    // Rule cards drag-reorder + drop target
    this.root.querySelectorAll<HTMLElement>(".block-card").forEach((card) => {
      const ridx = Number(card.dataset.ridx);
      card.ondragstart = (e) => {
        this.dragRuleIdx = ridx;
        this.dragPaletteIdx = null;
        card.classList.add("dragging");
        e.dataTransfer?.setData("text/plain", `rule:${ridx}`);
      };
      card.ondragend = () => {
        card.classList.remove("dragging");
        this.dragRuleIdx = null;
      };
      card.ondragover = (e) => {
        e.preventDefault();
        card.classList.add("drag-over");
      };
      card.ondragleave = () => card.classList.remove("drag-over");
      card.ondrop = (e) => {
        e.preventDefault();
        e.stopPropagation();
        card.classList.remove("drag-over");
        if (this.dragPaletteIdx !== null) {
          this.addFromPalette(this.dragPaletteIdx, ridx);
          this.dragPaletteIdx = null;
        } else if (this.dragRuleIdx !== null) {
          this.moveRule(this.dragRuleIdx, ridx);
          this.dragRuleIdx = null;
        }
      };
    });

    // Inline editors
    this.root.querySelectorAll<HTMLSelectElement>(".blk-cond").forEach((sel) => {
      sel.onchange = () => {
        const idx = Number(sel.dataset.ridx);
        const kind = sel.value as ConditionKind;
        const meta = CONDITION_CATALOG.find((c) => c.kind === kind);
        this.graph.rules[idx].condition = kind;
        if (meta) this.graph.rules[idx].value = meta.defaultValue;
        this.render();
      };
    });

    this.root.querySelectorAll<HTMLSelectElement>(".blk-act").forEach((sel) => {
      sel.onchange = () => {
        const idx = Number(sel.dataset.ridx);
        this.graph.rules[idx].action = sel.value as ActionKind;
        this.render();
      };
    });

    this.root.querySelectorAll<HTMLInputElement>(".blk-val").forEach((inp) => {
      inp.onchange = () => {
        const idx = Number(inp.dataset.ridx);
        this.graph.rules[idx].value = Number(inp.value) || 0;
        if (this.showPreview) this.render();
      };
    });

    this.root.querySelectorAll<HTMLInputElement>(".blk-say").forEach((inp) => {
      inp.onchange = () => {
        const idx = Number(inp.dataset.ridx);
        this.graph.rules[idx].say = inp.value;
        if (this.showPreview) this.render();
      };
    });

    // Reorder / delete buttons
    this.root.querySelectorAll<HTMLButtonElement>("button[data-up]").forEach((btn) => {
      btn.onclick = () => this.moveRule(Number(btn.dataset.up), Number(btn.dataset.up) - 1);
    });
    this.root.querySelectorAll<HTMLButtonElement>("button[data-down]").forEach((btn) => {
      btn.onclick = () => this.moveRule(Number(btn.dataset.down), Number(btn.dataset.down) + 1);
    });
    this.root.querySelectorAll<HTMLButtonElement>("button[data-del]").forEach((btn) => {
      btn.onclick = () => {
        this.graph.rules.splice(Number(btn.dataset.del), 1);
        this.render();
      };
    });

    // Primary compile / preview / eject buttons
    const btnCompile = this.root.querySelector<HTMLButtonElement>("#btn-compile-blocks");
    if (btnCompile) {
      btnCompile.onclick = () => {
        const lua = transpileBlockGraphToLua(this.graph);
        this.callbacks.onUploadBlocks(lua, JSON.stringify(this.graph), graphRequiresBuildModule(this.graph));
      };
    }

    const btnPreview = this.root.querySelector<HTMLButtonElement>("#btn-toggle-lua-preview");
    if (btnPreview) {
      btnPreview.onclick = () => {
        this.showPreview = !this.showPreview;
        this.render();
      };
    }

    const btnEject = this.root.querySelector<HTMLButtonElement>("#btn-eject-lua");
    if (btnEject) {
      btnEject.onclick = () => {
        this.callbacks.onEjectToLua(transpileBlockGraphToLua(this.graph));
      };
    }
  }

  private escapeHtml(s: string): string {
    return s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
  }

  private escapeAttr(s: string): string {
    return this.escapeHtml(s).replace(/"/g, "&quot;");
  }
}
