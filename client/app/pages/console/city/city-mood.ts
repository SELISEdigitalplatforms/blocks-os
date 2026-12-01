/**
 * The city's time of day. Golden hour is the sunset scene; daylight is the same city at midday:
 * clear blue sky, a high sun, short neutral shadows, fresh greens and white clouds. In dark mode
 * golden hour becomes dusk and daylight a clear moonlit night.
 *
 * Every scene colour lives here, one full class string per surface, so the two moods stay
 * comparable at a glance and Tailwind can see every class.
 */
export type CityMood = "golden" | "day";

export type ScenePalette = {
  /** Sky behind the header and both views. */
  sky: string;
  slabLeft: string;
  slabRight: string;
  lawn: string;
  pavement: string;
  street: string;
  lot: string;
  pond: string;
  /** Shadows cast on the ground by towers and trees. */
  shadow: string;
  trunk: string;
  pineLit: string;
  pineShade: string;
  crown: string;
  crownLit: string;
  /** The rim of a round crown that catches the low sun; hidden at midday. */
  crownRim: string;
  cloudUnder: string;
  cloudTop: string;
  cloudPuffs: string;
  sunDisk: string;
  sunGlowInner: string;
  sunGlowMid: string;
  sunGlowOuter: string;
  /** The 2D view's sun, a CSS disc with a glow. */
  sunCss: string;
  /** The 2D street. */
  kerb: string;
  walk: string;
  facadeFrame: string;
  plinth: string;
  roofLedge: string;
  treeCss: string;
};

export const SCENE: Record<CityMood, ScenePalette> = {
  golden: {
    sky: "bg-[linear-gradient(180deg,hsl(258_50%_93%)_0%,hsl(334_70%_91%)_36%,hsl(22_92%_87%)_70%,hsl(40_96%_85%)_100%)] dark:bg-[linear-gradient(180deg,hsl(248_34%_13%)_0%,hsl(298_24%_18%)_42%,hsl(14_42%_23%)_76%,hsl(32_46%_27%)_100%)]",
    slabLeft: "fill-[hsl(30_32%_80%)] dark:fill-[hsl(24_14%_19%)]",
    slabRight: "fill-[hsl(22_26%_68%)] dark:fill-[hsl(24_14%_14%)]",
    lawn: "fill-[hsl(66_42%_80%)] dark:fill-[hsl(76_16%_19%)]",
    pavement: "fill-[hsl(34_52%_91%)] dark:fill-[hsl(24_14%_21%)]",
    street: "stroke-[hsl(38_90%_97%)] dark:stroke-[hsl(30_20%_34%)]",
    lot: "fill-[hsl(36_80%_96%)] stroke-[hsl(28_40%_84%)] dark:fill-card dark:stroke-border",
    pond: "fill-[hsl(22_85%_82%)] stroke-[hsl(40_95%_92%)] dark:fill-[hsl(276_24%_30%)] dark:stroke-[hsl(28_45%_42%)]",
    shadow: "fill-[hsl(262_45%_28%/0.15)] dark:fill-black/35",
    trunk: "stroke-[hsl(28_30%_42%)] dark:stroke-[hsl(28_22%_36%)]",
    pineLit: "fill-[hsl(78_44%_50%)] dark:fill-[hsl(96_24%_36%)]",
    pineShade: "fill-[hsl(158_38%_28%)] dark:fill-[hsl(170_26%_20%)]",
    crown: "fill-[hsl(140_34%_34%)] dark:fill-[hsl(150_24%_24%)]",
    crownLit: "fill-[hsl(88_42%_48%)] dark:fill-[hsl(96_24%_34%)]",
    crownRim: "fill-[hsl(48_90%_66%/0.75)] dark:fill-[hsl(36_80%_52%/0.45)]",
    cloudUnder: "fill-[hsl(10_75%_84%)] dark:fill-[hsl(320_28%_30%/0.7)]",
    cloudTop:
      "fill-[hsl(38_100%_96%)] stroke-[hsl(18_70%_84%)] dark:fill-[hsl(24_40%_44%/0.75)] dark:stroke-[hsl(24_40%_52%/0.6)]",
    cloudPuffs: "fill-[hsl(38_100%_96%)] dark:fill-[hsl(24_40%_44%/0.75)]",
    sunDisk: "fill-[hsl(44_100%_74%)] dark:fill-[hsl(26_95%_62%)]",
    sunGlowInner:
      "[stop-color:hsl(42_100%_76%)] [stop-opacity:0.95] dark:[stop-color:hsl(24_95%_60%)] dark:[stop-opacity:0.7]",
    sunGlowMid:
      "[stop-color:hsl(30_100%_74%)] [stop-opacity:0.4] dark:[stop-color:hsl(14_80%_50%)] dark:[stop-opacity:0.3]",
    sunGlowOuter: "[stop-color:hsl(24_100%_80%)] [stop-opacity:0]",
    sunCss:
      "bg-[hsl(44_100%_74%)] shadow-[0_0_60px_30px_hsl(36_100%_76%/0.55)] dark:bg-[hsl(26_95%_62%)] dark:shadow-[0_0_60px_30px_hsl(18_80%_50%/0.35)]",
    kerb: "bg-[hsl(66_42%_72%)] dark:bg-[hsl(76_16%_22%)]",
    walk: "bg-[hsl(34_52%_91%/0.85)] dark:bg-[hsl(24_14%_18%/0.9)]",
    facadeFrame: "bg-[hsl(28_30%_82%)] dark:bg-[hsl(24_12%_22%)]",
    plinth: "bg-[hsl(30_32%_76%)] dark:bg-[hsl(24_12%_26%)]",
    roofLedge: "bg-card shadow-[inset_0_-1px_0_hsl(28_30%_80%)]",
    treeCss:
      "bg-[hsl(140_34%_36%)] shadow-[inset_-4px_-3px_0_hsl(150_36%_26%),inset_3px_3px_0_hsl(70_50%_58%)] dark:bg-[hsl(150_22%_26%)]",
  },
  day: {
    sky: "bg-[linear-gradient(180deg,hsl(206_82%_80%)_0%,hsl(200_78%_88%)_45%,hsl(192_60%_94%)_80%,hsl(150_30%_93%)_100%)] dark:bg-[linear-gradient(180deg,hsl(226_48%_10%)_0%,hsl(222_42%_15%)_55%,hsl(214_36%_21%)_100%)]",
    slabLeft: "fill-[hsl(30_14%_80%)] dark:fill-[hsl(220_18%_18%)]",
    slabRight: "fill-[hsl(30_12%_70%)] dark:fill-[hsl(220_18%_13%)]",
    lawn: "fill-[hsl(110_40%_78%)] dark:fill-[hsl(140_20%_18%)]",
    pavement: "fill-[hsl(210_20%_95%)] dark:fill-[hsl(220_16%_22%)]",
    street: "stroke-white dark:stroke-[hsl(220_14%_34%)]",
    lot: "fill-white stroke-[hsl(210_18%_86%)] dark:fill-card dark:stroke-border",
    pond: "fill-[hsl(200_80%_76%)] stroke-[hsl(200_90%_90%)] dark:fill-[hsl(214_45%_28%)] dark:stroke-[hsl(214_40%_40%)]",
    shadow: "fill-black/[0.07] dark:fill-black/30",
    trunk: "stroke-[hsl(28_30%_40%)] dark:stroke-[hsl(28_18%_34%)]",
    pineLit: "fill-[hsl(140_42%_46%)] dark:fill-[hsl(150_24%_32%)]",
    pineShade: "fill-[hsl(152_46%_30%)] dark:fill-[hsl(158_28%_22%)]",
    crown: "fill-[hsl(140_40%_36%)] dark:fill-[hsl(150_24%_24%)]",
    crownLit: "fill-[hsl(118_42%_52%)] dark:fill-[hsl(140_22%_32%)]",
    crownRim: "fill-transparent",
    cloudUnder: "fill-[hsl(208_40%_86%)] dark:fill-white/[0.05]",
    cloudTop: "fill-white stroke-[hsl(208_40%_86%)] dark:fill-white/[0.12] dark:stroke-white/20",
    cloudPuffs: "fill-white dark:fill-white/[0.12]",
    sunDisk: "fill-[hsl(52_100%_86%)] dark:fill-[hsl(48_30%_88%)]",
    sunGlowInner:
      "[stop-color:hsl(52_100%_92%)] [stop-opacity:0.9] dark:[stop-color:hsl(210_40%_80%)] dark:[stop-opacity:0.35]",
    sunGlowMid:
      "[stop-color:hsl(50_100%_88%)] [stop-opacity:0.35] dark:[stop-color:hsl(210_40%_70%)] dark:[stop-opacity:0.12]",
    sunGlowOuter: "[stop-color:hsl(200_80%_90%)] [stop-opacity:0]",
    sunCss:
      "bg-[hsl(52_100%_86%)] shadow-[0_0_50px_24px_hsl(52_100%_88%/0.6)] dark:bg-[hsl(48_30%_88%)] dark:shadow-[0_0_40px_16px_hsl(210_40%_80%/0.25)]",
    kerb: "bg-[hsl(110_40%_68%)] dark:bg-[hsl(140_20%_20%)]",
    walk: "bg-[hsl(210_20%_95%/0.9)] dark:bg-[hsl(220_16%_16%/0.9)]",
    facadeFrame: "bg-[hsl(210_16%_84%)] dark:bg-[hsl(220_16%_22%)]",
    plinth: "bg-[hsl(210_12%_76%)] dark:bg-[hsl(220_14%_26%)]",
    roofLedge: "bg-card shadow-[inset_0_-1px_0_hsl(210_16%_82%)]",
    treeCss:
      "bg-[hsl(140_40%_38%)] shadow-[inset_-4px_-3px_0_hsl(152_44%_28%),inset_3px_3px_0_hsl(110_45%_56%)] dark:bg-[hsl(150_22%_26%)]",
  },
};
