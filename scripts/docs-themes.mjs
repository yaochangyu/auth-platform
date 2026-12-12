// 對應 to-html 技能 references/themes.md 之完整 30 組亮／暗雙主題配色名詞庫

function deriveTokens(p, isDark) {
  return {
    bg: p.bg,
    surface: p.surface,
    raised: p.raised,
    ink: p.ink,
    ink2: p.ink2,
    muted: p.muted,
    rule: p.rule,
    ruleStrong: p.ruleStrong,
    accent: p.accent,
    accentInk: p.accentInk || (isDark ? '#141518' : '#ffffff'),
    accentSoft: p.accentSoft,
    link: p.link || p.accent,
    codeBg: p.codeBg || (isDark ? p.surface : p.raised),
    codeInk: p.codeInk || p.ink,
    svgPaper: p.surface,
    svgNode: p.raised,
    svgStroke: p.ruleStrong,
    svgAccent: p.accent,
    svgAccentFill: p.accentSoft,
  };
}

function theme(id, slug, name, category, lightName, darkName, light, dark) {
  return {
    id,
    slug,
    name,
    category,
    lightName,
    darkName,
    light: deriveTokens(light, false),
    dark: deriveTokens(dark, true),
  };
}

export const THEMES = [
  theme(
    1, 'universal-neutral', '通用平衡', '通用平衡', '暖白紙感', '深石墨',
    { bg: '#faf9f5', surface: '#ffffff', raised: '#f3f1ea', ink: '#1a1917', ink2: '#4a4843', muted: '#6b6962', rule: '#e2dfd5', ruleStrong: '#c9c5b8', accent: '#b85c3e', accentSoft: '#f6e7e1', link: '#994529' },
    { bg: '#151619', surface: '#1d1f24', raised: '#262930', ink: '#eceae4', ink2: '#c4c0b6', muted: '#939087', rule: '#2f333c', ruleStrong: '#454a56', accent: '#e08b6d', accentSoft: '#31231f', link: '#eba187' }
  ),
  theme(
    2, 'deep-slate', '維運工程', '技術文件與維運', '冷灰霧白', '深海墨藍',
    { bg: '#f5f7fa', surface: '#ffffff', raised: '#eaeff5', ink: '#16202e', ink2: '#3f4c5e', muted: '#5d6c80', rule: '#dce3ec', ruleStrong: '#bac6d6', accent: '#2563a8', accentSoft: '#e5effa', link: '#1d4f8a' },
    { bg: '#0f1722', surface: '#162130', raised: '#1e2c40', ink: '#e6edf6', ink2: '#b8c5d6', muted: '#8596ad', rule: '#25354b', ruleStrong: '#394f6e', accent: '#62a8ea', accentSoft: '#19304a', link: '#83bdf2' }
  ),
  theme(
    3, 'editorial-ivory', '雜誌專刊', '專刊編輯與報告', '象牙白', '暖炭黑',
    { bg: '#fbf8f1', surface: '#ffffff', raised: '#f3ede1', ink: '#1f1b16', ink2: '#4d453b', muted: '#6e6559', rule: '#e6dfd0', ruleStrong: '#ccc1ad', accent: '#a84b2c', accentSoft: '#f8e9e2', link: '#8e3b1f' },
    { bg: '#191614', surface: '#221e1b', raised: '#2c2723', ink: '#f2ece2', ink2: '#cac0b2', muted: '#9a9083', rule: '#352f29', ruleStrong: '#4c443c', accent: '#df8563', accentSoft: '#36231c', link: '#e99e81' }
  ),
  theme(
    4, 'newsprint', '財經分析', '專刊編輯與報告', '淡報紙粉', '深炭灰',
    { bg: '#f7f3ee', surface: '#fffdf9', raised: '#ede7df', ink: '#1e1917', ink2: '#4a413d', muted: '#6b605b', rule: '#dfd6cc', ruleStrong: '#c4b8ab', accent: '#8e2d39', accentSoft: '#f4e3e6', link: '#78222d' },
    { bg: '#161515', surface: '#201e1e', raised: '#2a2727', ink: '#eee9e5', ink2: '#c5bdb7', muted: '#958c86', rule: '#343030', ruleStrong: '#4c4646', accent: '#e07b87', accentSoft: '#351f23', link: '#ea959f' }
  ),
  theme(
    5, 'obsidian', '現代開發', '技術文件與維運', '純淨冷白', '黑曜石',
    { bg: '#f8f9fb', surface: '#ffffff', raised: '#eef1f5', ink: '#14171c', ink2: '#3f4550', muted: '#5e6675', rule: '#e1e5ec', ruleStrong: '#c4cbd6', accent: '#3358d4', accentSoft: '#e8edfc', link: '#2748b8' },
    { bg: '#101114', surface: '#181a1f', raised: '#21242b', ink: '#eceff4', ink2: '#bec4cf', muted: '#8c94a3', rule: '#2a2e37', ruleStrong: '#404654', accent: '#7aa2f7', accentSoft: '#1e2840', link: '#96b7fa' }
  ),
  theme(
    6, 'industrial', '工業藍圖', '技術文件與維運', '砂岩米灰', '槍鐵灰',
    { bg: '#f5f4f0', surface: '#fcfbf8', raised: '#e9e7e0', ink: '#1b1b19', ink2: '#474641', muted: '#66645d', rule: '#dad7cd', ruleStrong: '#bdb9ab', accent: '#b84c18', accentSoft: '#f7e6dc', link: '#9a3c10' },
    { bg: '#181a1c', surface: '#212427', raised: '#2b2f33', ink: '#edece8', ink2: '#c2c0b9', muted: '#919089', rule: '#34393f', ruleStrong: '#4b525a', accent: '#ea8648', accentSoft: '#38251a', link: '#f09e6a' }
  ),
  theme(
    7, 'typewriter', '終端日誌', '技術文件與維運', '打字機米紙', '深黑棕',
    { bg: '#f6f2e6', surface: '#fcfaf2', raised: '#eae3d0', ink: '#211d15', ink2: '#4d4637', muted: '#6b6250', rule: '#dcd3bd', ruleStrong: '#bfb397', accent: '#8c5a12', accentSoft: '#f3e9d3', link: '#73480b' },
    { bg: '#16130f', surface: '#201c16', raised: '#2b251d', ink: '#efe9dc', ink2: '#c8bea9', muted: '#998f7a', rule: '#362f25', ruleStrong: '#4f4537', accent: '#e0a94c', accentSoft: '#352a16', link: '#eab968' }
  ),
  theme(
    8, 'swiss-mono', '瑞士建築', '極簡設計與協作', '水泥灰白', 'OLED 純黑',
    { bg: '#f3f3f1', surface: '#ffffff', raised: '#e7e7e4', ink: '#111111', ink2: '#3d3d3d', muted: '#606060', rule: '#dadad6', ruleStrong: '#b8b8b2', accent: '#1240ab', accentSoft: '#e4ebfa', link: '#0e338c' },
    { bg: '#0c0c0d', surface: '#151517', raised: '#1f1f22', ink: '#f2f2f0', ink2: '#c5c5c2', muted: '#91918d', rule: '#2a2a2e', ruleStrong: '#424248', accent: '#6d9bff', accentSoft: '#182442', link: '#8fb3ff' }
  ),
  theme(
    9, 'sage-chalk', '黑板筆記', '長文閱讀與護眼', '鼠尾草淡灰', '黑板灰綠',
    { bg: '#f3f5f1', surface: '#fafcf8', raised: '#e6ebe2', ink: '#1a2219', ink2: '#414d3f', muted: '#5e6d5c', rule: '#d5ddd0', ruleStrong: '#b6c2af', accent: '#426b3e', accentSoft: '#e4eee2', link: '#335730' },
    { bg: '#151b16', surface: '#1d251e', raised: '#263128', ink: '#e8eee6', ink2: '#bcc7ba', muted: '#8c9989', rule: '#2f3b31', ruleStrong: '#455748', accent: '#89bd82', accentSoft: '#213323', link: '#a2cda0' }
  ),
  theme(
    10, 'solarized', '經典護眼', '長文閱讀與護眼', '奶油米黃', '深藍綠',
    { bg: '#fdf6e3', surface: '#fffdf6', raised: '#eee8d5', ink: '#073642', ink2: '#3f5961', muted: '#586e75', rule: '#e2dac2', ruleStrong: '#c7bda0', accent: '#268bd2', accentSoft: '#e5f0f7', link: '#1b6fa8' },
    { bg: '#002b36', surface: '#073642', raised: '#0d4452', ink: '#eee8d5', ink2: '#c2ccca', muted: '#93a1a1', rule: '#154b58', ruleStrong: '#2a6675', accent: '#4ea7e3', accentSoft: '#0d3f57', link: '#72bceb' }
  ),
  theme(
    11, 'kindle-sepia', '復古書頁', '長文閱讀與護眼', '柔黃羊皮紙', '深烘焙咖啡',
    { bg: '#f4ecd8', surface: '#faf4e6', raised: '#e9dfc5', ink: '#2b2116', ink2: '#544533', muted: '#6f5e4a', rule: '#dcd0b2', ruleStrong: '#bfb08d', accent: '#993d28', accentSoft: '#f2dfd6', link: '#7e301e' },
    { bg: '#1b1511', surface: '#241c17', raised: '#2f251e', ink: '#f0e6d8', ink2: '#c8baa7', muted: '#9b8d7a', rule: '#3a2e25', ruleStrong: '#524236', accent: '#dc8068', accentSoft: '#38221c', link: '#e69b87' }
  ),
  theme(
    12, 'nord', '北歐雪霧', '極簡設計與協作', '雪霧冷白', '極夜灰藍',
    { bg: '#eceff4', surface: '#f8fafc', raised: '#e5e9f0', ink: '#2e3440', ink2: '#434c5e', muted: '#5e687a', rule: '#d8dee9', ruleStrong: '#bcc5d4', accent: '#3d6b99', accentSoft: '#e3ecf5', link: '#2e557d' },
    { bg: '#222731', surface: '#2a303c', raised: '#333b49', ink: '#eceff4', ink2: '#c9d0dc', muted: '#96a0b0', rule: '#3b4252', ruleStrong: '#4c566a', accent: '#88c0d0', accentSoft: '#253945', link: '#9ed0de' }
  ),
  theme(
    13, 'catppuccin', '柔霧拿鐵', '極簡設計與協作', '柔霧拿鐵', '柔暮深灰',
    { bg: '#eff1f5', surface: '#fafbfd', raised: '#e6e9ef', ink: '#313447', ink2: '#4c4f69', muted: '#686c84', rule: '#dce0e8', ruleStrong: '#bcc0cc', accent: '#1e66f5', accentSoft: '#e4ecfd', link: '#1752cc' },
    { bg: '#1e1e2e', surface: '#252639', raised: '#2e3046', ink: '#cdd6f4', ink2: '#b3bce0', muted: '#8c94b8', rule: '#363850', ruleStrong: '#4a4d6a', accent: '#89b4fa', accentSoft: '#26324d', link: '#a6c7fc' }
  ),
  theme(
    14, 'washi', '日式和紙', '長文閱讀與護眼', '淡灰綠和紙', '墨汁深灰',
    { bg: '#f4f5f0', surface: '#fcfcf9', raised: '#e8eae1', ink: '#1d221c', ink2: '#464d44', muted: '#646c61', rule: '#d7dbd0', ruleStrong: '#b9bfb0', accent: '#486b42', accentSoft: '#e5ede3', link: '#375532' },
    { bg: '#171916', surface: '#20231e', raised: '#2a2e27', ink: '#eaede6', ink2: '#c2c7bd', muted: '#91978c', rule: '#32372f', ruleStrong: '#485043', accent: '#94bd8b', accentSoft: '#233120', link: '#add0a5' }
  ),
  theme(
    15, 'gruvbox', '復古暖木', '長文閱讀與護眼', '復古米黃', '暖深褐灰',
    { bg: '#fbf1c7', surface: '#fff9e1', raised: '#ebdbb2', ink: '#282828', ink2: '#504945', muted: '#665c54', rule: '#dfcf9f', ruleStrong: '#bfa977', accent: '#af3a03', accentSoft: '#f5e1cf', link: '#943002' },
    { bg: '#1d2021', surface: '#282828', raised: '#32302f', ink: '#ebdbb2', ink2: '#d5c4a1', muted: '#a89984', rule: '#3c3836', ruleStrong: '#504945', accent: '#fe8019', accentSoft: '#3b281c', link: '#fabd2f' }
  ),
  theme(
    16, 'everforest', '森林柔光', '長文閱讀與護眼', '薄霧暖白', '深森林灰綠',
    { bg: '#f8f5e8', surface: '#fdfbf2', raised: '#ede8d5', ink: '#2b3329', ink2: '#4e594b', muted: '#687364', rule: '#dcd7c3', ruleStrong: '#bdb79e', accent: '#4d7740', accentSoft: '#e6eee0', link: '#3c6031' },
    { bg: '#1e2420', surface: '#262e29', raised: '#303933', ink: '#e7e2d1', ink2: '#c5c1af', muted: '#949888', rule: '#38433c', ruleStrong: '#4d5b52', accent: '#a7c080', accentSoft: '#293728', link: '#bbd09a' }
  ),
  theme(
    17, 'rose-pine', '玫瑰松木', '極簡設計與協作', '黎明粉白', '暮夜紫墨',
    { bg: '#faf4ed', surface: '#fffaf3', raised: '#f2e9e1', ink: '#3d3852', ink2: '#575279', muted: '#6f6a8d', rule: '#e4dbd5', ruleStrong: '#c9beb8', accent: '#9e4743', accentSoft: '#f6e4e2', link: '#853834' },
    { bg: '#191724', surface: '#1f1d2e', raised: '#26233a', ink: '#e0def4', ink2: '#bcb8d6', muted: '#908caa', rule: '#2f2c44', ruleStrong: '#444061', accent: '#ebbcba', accentSoft: '#362735', link: '#f0cecc' }
  ),
  theme(
    18, 'tokyo-night', '東京夜色', '技術文件與維運', '晴空灰白', '東京靛夜',
    { bg: '#f2f3f7', surface: '#ffffff', raised: '#e5e8f0', ink: '#1e2233', ink2: '#434a66', muted: '#606887', rule: '#d6dbe8', ruleStrong: '#b5bdd4', accent: '#34548a', accentSoft: '#e3e9f6', link: '#274270' },
    { bg: '#1a1b26', surface: '#212333', raised: '#292c40', ink: '#c8d3f5', ink2: '#a9b1d6', muted: '#828bb8', rule: '#2f334d', ruleStrong: '#414868', accent: '#7aa2f7', accentSoft: '#222b47', link: '#98b7fa' }
  ),
  theme(
    19, 'classic-print', '活版印刷', '專刊編輯與報告', '再生新聞紙', '松煙墨黑',
    { bg: '#f5f2eb', surface: '#fcfbf7', raised: '#eae5da', ink: '#181816', ink2: '#42423d', muted: '#64635c', rule: '#dad4c8', ruleStrong: '#bab2a2', accent: '#a82b24', accentSoft: '#f6e2e0', link: '#8a201b' },
    { bg: '#141413', surface: '#1d1d1b', raised: '#272724', ink: '#efede6', ink2: '#c4c1b7', muted: '#939085', rule: '#31312d', ruleStrong: '#484842', accent: '#e06b64', accentSoft: '#351f1e', link: '#eb8983' }
  ),
  theme(
    20, 'apple-gray', '原生極簡', '極簡設計與協作', '雪白微灰', '太空深灰',
    { bg: '#f5f5f7', surface: '#ffffff', raised: '#ebebef', ink: '#1d1d1f', ink2: '#424245', muted: '#636368', rule: '#dfdpe3'.replace('p','d'), ruleStrong: '#c4c4ca', accent: '#0062cc', accentSoft: '#e5f0fc', link: '#0051a8' },
    { bg: '#161618', surface: '#1e1e21', raised: '#28282c', ink: '#f5f5f7', ink2: '#c7c7cc', muted: '#94949c', rule: '#2e2e33', ruleStrong: '#44444b', accent: '#5ea4ff', accentSoft: '#1b2b42', link: '#80b8ff' }
  ),
  theme(
    21, 'morandi-muted', '莫蘭迪灰', '極簡設計與協作', '燕麥米灰', '灰褐炭黑',
    { bg: '#f3f1ed', surface: '#fbfaf8', raised: '#e8e4de', ink: '#252321', ink2: '#4e4a45', muted: '#6b665f', rule: '#dad5cd', ruleStrong: '#bdb6ac', accent: '#556c78', accentSoft: '#e5ebee', link: '#425661' },
    { bg: '#1b1a18', surface: '#242220', raised: '#2e2b28', ink: '#ece9e4', ink2: '#c5c0b9', muted: '#959088', rule: '#36332f', ruleStrong: '#4c4842', accent: '#8caab8', accentSoft: '#232d32', link: '#a6c0cc' }
  ),
  theme(
    22, 'muji-cotton', '無印樸實', '專刊編輯與報告', '無漂白棉紙', '深褐鐵灰',
    { bg: '#f7f4ee', surface: '#fdfcf8', raised: '#ece7dd', ink: '#26221e', ink2: '#504941', muted: '#6d655c', rule: '#dfd9cc', ruleStrong: '#c2b9a8', accent: '#803932', accentSoft: '#f2e3e1', link: '#692d27' },
    { bg: '#1a1816', surface: '#23201d', raised: '#2d2925', ink: '#efeae2', ink2: '#c7bfb4', muted: '#978f84', rule: '#36312c', ruleStrong: '#4e463f', accent: '#cf7d74', accentSoft: '#352220', link: '#de9991' }
  ),
  theme(
    23, 'oxford-academic', '學院牛津', '專刊編輯與報告', '圖書館羊皮', '深海軍墨',
    { bg: '#f8f5ec', surface: '#fffdf7', raised: '#ece6d6', ink: '#1a202c', ink2: '#3f4756', muted: '#5d6574', rule: '#ded6c2', ruleStrong: '#bfb49b', accent: '#7a2832', accentSoft: '#f3e3e5', link: '#631e27' },
    { bg: '#0f1624', surface: '#172133', raised: '#202d42', ink: '#efeae0', ink2: '#c7c1b6', muted: '#95948f', rule: '#26344b', ruleStrong: '#3b4e6d', accent: '#d9a45b', accentSoft: '#332919', link: '#e5b97a' }
  ),
  theme(
    24, 'blueprint-slate', '工程藍圖', '技術文件與維運', '製圖白', '藍圖深靛',
    { bg: '#f4f7fb', surface: '#ffffff', raised: '#e7eef7', ink: '#112238', ink2: '#354b66', muted: '#546b87', rule: '#d5e0ee', ruleStrong: '#b2c4db', accent: '#195ca8', accentSoft: '#e2edf9', link: '#134987' },
    { bg: '#0d1829', surface: '#132238', raised: '#1b2e4a', ink: '#e8f1fc', ink2: '#b8cae0', muted: '#859cb8', rule: '#223756', ruleStrong: '#34507a', accent: '#56b6e8', accentSoft: '#163147', link: '#7ac7ef' }
  ),
  theme(
    25, 'notion-clean', '極簡筆記', '極簡設計與協作', '純淨白紙', '柔碳深灰',
    { bg: '#ffffff', surface: '#ffffff', raised: '#f7f6f3', ink: '#1f1e1b', ink2: '#474540', muted: '#6b6861', rule: '#e9e7e2', ruleStrong: '#cfccc4', accent: '#2f6fad', accentSoft: '#e7f0f9', link: '#255a8d' },
    { bg: '#191919', surface: '#202020', raised: '#2a2a2a', ink: '#ebebea', ink2: '#c2c2c0', muted: '#929290', rule: '#303030', ruleStrong: '#464646', accent: '#6fa8dc', accentSoft: '#1f2e3d', link: '#90bde6' }
  ),
  theme(
    26, 'dracula-soft', '月光柔紫', '長文閱讀與護眼', '柔和粉白', '暮色深紫灰',
    { bg: '#f8f7fa', surface: '#ffffff', raised: '#eeeaf4', ink: '#24212e', ink2: '#4c4661', muted: '#696282', rule: '#e0dae8', ruleStrong: '#c2b9d1', accent: '#6844ad', accentSoft: '#eee7fa', link: '#543591' },
    { bg: '#21222c', surface: '#282a36', raised: '#313442', ink: '#f2f2ed', ink2: '#c7c9d6', muted: '#9598ad', rule: '#393c4d', ruleStrong: '#4e5269', accent: '#b48ef2', accentSoft: '#302945', link: '#c8abfa' }
  ),
  theme(
    27, 'monochrome-ink', '單色水墨', '專刊編輯與報告', '宣紙白', '濃墨黑',
    { bg: '#faf9f6', surface: '#ffffff', raised: '#f0eee8', ink: '#141414', ink2: '#40403e', muted: '#666662', rule: '#e0ded7', ruleStrong: '#c2bfb5', accent: '#9e2a22', accentSoft: '#f5e3e1', link: '#822019' },
    { bg: '#111111', surface: '#191919', raised: '#242424', ink: '#f0eee9', ink2: '#c4c2bc', muted: '#918f8a', rule: '#2d2d2d', ruleStrong: '#444444', accent: '#e06c64', accentSoft: '#331d1b', link: '#eb8b84' }
  ),
  theme(
    28, 'scandi-birch', '北歐白樺', '極簡設計與協作', '白樺淡木', '燻木深灰',
    { bg: '#f8f6f2', surface: '#ffffff', raised: '#eeeae2', ink: '#1f2326', ink2: '#474e54', muted: '#656d73', rule: '#e0dbd1', ruleStrong: '#c2bbb0', accent: '#2c6478', accentSoft: '#e4eff2', link: '#214f60' },
    { bg: '#181a1b', surface: '#212426', raised: '#2b2f32', ink: '#eeece8', ink2: '#c4c2bd', muted: '#94928c', rule: '#33383b', ruleStrong: '#4a5156', accent: '#7cb5c7', accentSoft: '#1f3036', link: '#98c8d6' }
  ),
  theme(
    29, 'atom-one', '經典編譯', '技術文件與維運', '淺灰畫布', '深石板灰',
    { bg: '#f6f7f9', surface: '#ffffff', raised: '#ebedf2', ink: '#23262e', ink2: '#484e5c', muted: '#646c7d', rule: '#dcdfe6', ruleStrong: '#bcc2cf', accent: '#2d68c4', accentSoft: '#e6eefb', link: '#2253a3' },
    { bg: '#1e2127', surface: '#262a32', raised: '#2f343e', ink: '#e5e9f0', ink2: '#bcc3d1', muted: '#8c95a6', rule: '#353b47', ruleStrong: '#4b5363', accent: '#61afef', accentSoft: '#203142', link: '#82c1f4' }
  ),
  theme(
    30, 'cockpit-slate', '夜航儀表', '技術文件與維運', '航空灰白', '機艙炭黑',
    { bg: '#f3f5f6', surface: '#ffffff', raised: '#e6eaec', ink: '#161b1e', ink2: '#3f484e', muted: '#5d686f', rule: '#d6dce0', ruleStrong: '#b5bec4', accent: '#945208', accentSoft: '#f6ead9', link: '#784104' },
    { bg: '#121518', surface: '#1a1e22', raised: '#23292e', ink: '#eaeef0', ink2: '#bfc6cb', muted: '#8e979e', rule: '#2c333a', ruleStrong: '#424b54', accent: '#e5a044', accentSoft: '#352817', link: '#edb568' }
  ),
];

export function resolveTheme(input) {
  if (input === undefined || input === null || input === '') {
    return THEMES[0];
  }
  const q = String(input).trim();
  const num = Number(q);
  if (Number.isInteger(num) && num >= 1 && num <= THEMES.length) {
    return THEMES[num - 1];
  }
  const lower = q.toLowerCase();
  const found = THEMES.find(
    (t) =>
      t.slug.toLowerCase() === lower ||
      t.name.toLowerCase() === lower ||
      t.lightName.toLowerCase() === lower ||
      t.darkName.toLowerCase() === lower
  );
  if (!found) {
    throw new Error(`找不到配色風格「${q}」。請執行 node scripts/build-docs.mjs --list-themes 查看可用清單。`);
  }
  return found;
}
