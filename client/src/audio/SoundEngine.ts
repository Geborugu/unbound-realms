import { WorldEventDto } from "../protocol";

/**
 * Lightweight zero-dependency WebAudio procedural SFX synthesizer.
 * Unlocks cleanly on first user gesture and throttles rapid combat sounds.
 */
export class SoundEngine {
  private ctx: AudioContext | null = null;
  private muted: boolean;
  private lastPlayed = new Map<string, number>();

  constructor() {
    this.muted = localStorage.getItem("unbound_muted") === "1";
  }

  public isMuted(): boolean {
    return this.muted;
  }

  public toggleMute(): boolean {
    this.muted = !this.muted;
    localStorage.setItem("unbound_muted", this.muted ? "1" : "0");
    return this.muted;
  }

  public unlock(): void {
    if (!this.ctx) {
      const AC = window.AudioContext || (window as unknown as { webkitAudioContext: typeof AudioContext }).webkitAudioContext;
      if (!AC) return;
      this.ctx = new AC();
    }
    if (this.ctx.state === "suspended") {
      this.ctx.resume().catch(() => {});
    }
  }

  private canPlay(tag: string, minGapMs: number): boolean {
    if (this.muted || !this.ctx || this.ctx.state !== "running") return false;
    const now = performance.now();
    const prev = this.lastPlayed.get(tag) ?? 0;
    if (now - prev < minGapMs) return false;
    this.lastPlayed.set(tag, now);
    return true;
  }

  private tone(
    type: OscillatorType,
    freqStart: number,
    freqEnd: number,
    durationSec: number,
    gainPeak = 0.08
  ): void {
    if (!this.ctx) return;
    const t = this.ctx.currentTime;
    const osc = this.ctx.createOscillator();
    const gain = this.ctx.createGain();
    osc.type = type;
    osc.frequency.setValueAtTime(Math.max(40, freqStart), t);
    osc.frequency.exponentialRampToValueAtTime(Math.max(40, freqEnd), t + durationSec);
    gain.gain.setValueAtTime(0.0001, t);
    gain.gain.linearRampToValueAtTime(gainPeak, t + 0.01);
    gain.gain.exponentialRampToValueAtTime(0.0001, t + durationSec);
    osc.connect(gain);
    gain.connect(this.ctx.destination);
    osc.start(t);
    osc.stop(t + durationSec + 0.02);
  }

  public handleWorldEvent(ev: WorldEventDto): void {
    switch (ev.type) {
      case "attack_hit":
        if (this.canPlay("hit", 65)) {
          const heavy = (ev.val ?? 0) >= 35;
          this.tone(heavy ? "sawtooth" : "triangle", heavy ? 180 : 280, heavy ? 60 : 95, heavy ? 0.14 : 0.08, heavy ? 0.11 : 0.07);
        }
        break;
      case "chain_arc":
        if (this.canPlay("chain", 90)) {
          this.tone("square", 920, 320, 0.12, 0.06);
        }
        break;
      case "ability_arc":
      case "dash":
        if (this.canPlay("whoosh", 90)) {
          this.tone("triangle", 420, 140, 0.12, 0.06);
        }
        break;
      case "radial_pulse":
      case "telegraph_detonate":
      case "screen_shake":
        if (this.canPlay("boom", 120)) {
          this.tone("sawtooth", 140, 42, 0.24, 0.12);
        }
        break;
      case "tile_build":
        if (this.canPlay("build", 80)) {
          this.tone("square", 260, 190, 0.09, 0.06);
        }
        break;
      case "tile_break":
        if (this.canPlay("dig", 90)) {
          this.tone("triangle", 190, 75, 0.15, 0.09);
        }
        break;
      case "interact":
        if (ev.key === "stairs" && this.canPlay("stairs", 150)) {
          this.tone("sine", 330, 520, 0.18, 0.08);
        } else if ((ev.key === "door_open" || ev.key === "door_close") && this.canPlay("door", 120)) {
          this.tone("square", 180, 120, 0.12, 0.07);
        }
        break;
      case "transform":
        if (this.canPlay("evo", 200)) {
          this.tone("triangle", 260, 780, 0.36, 0.10);
          setTimeout(() => this.tone("sine", 520, 1040, 0.28, 0.08), 110);
        }
        break;
      case "heal_num":
        if (this.canPlay("heal", 160)) {
          this.tone("sine", 540, 760, 0.11, 0.05);
        }
        break;
      case "emote":
        if (ev.key === "warcry" && this.canPlay("alarm", 600)) {
          this.tone("sawtooth", 220, 150, 0.30, 0.09);
        }
        break;
    }
  }
}
