<script setup lang="ts">
// 線條圖示（16×16，stroke 為 currentColor），風格接近 Fluent UI。
const props = withDefaults(defineProps<{ name: string; size?: number }>(), { size: 16 })

const paths: Record<string, string> = {
  home: 'M2.5 7.5 8 3l5.5 4.5M4 6.5V13h3V9.5h2V13h3V6.5',
  pulse: 'M1.5 8.5h3l2-5 3 9 2-4.5h3',
  migrate: 'M2 5h9.5M9 2.5 11.5 5 9 7.5M14 11H4.5M7 8.5 4.5 11 7 13.5',
  undo: 'M5 3 2.5 5.5 5 8M2.5 5.5h7a4 4 0 0 1 0 8H6',
  globe: 'M8 1.5a6.5 6.5 0 1 0 0 13 6.5 6.5 0 0 0 0-13zM1.5 8h13M8 1.5c1.8 1.9 2.7 4 2.7 6.5S9.8 12.6 8 14.5M8 1.5C6.2 3.4 5.3 5.5 5.3 8s.9 4.6 2.7 6.5',
  tool: 'M10.6 2.2a3.2 3.2 0 0 0-3.1 4.3L2.7 11.3a1.3 1.3 0 0 0 1.9 1.9l4.8-4.8a3.2 3.2 0 0 0 4.3-3.1l-1.9 1.9-1.8-.3-.3-1.8z',
  shield: 'M8 1.8 13 3.6v3.9c0 3.1-2.1 5.3-5 6.6-2.9-1.3-5-3.5-5-6.6V3.6zM5.6 7.9l1.7 1.7 3.1-3.2',
  report: 'M2.5 2.5h11v11h-11zM5 11V8M8 11V5.5M11 11V7',
  data: 'M2.5 3.5h11v9h-11zM2.5 6.5h11M2.5 9.5h11M6.5 3.5v9',
  model: 'M2.5 2.5h4v3h-4zM9.5 10.5h4v3h-4zM9.5 2.5h4v3h-4zM6.5 4h3M11.5 5.5v5',
  settings: 'M8 5.5a2.5 2.5 0 1 0 0 5 2.5 2.5 0 0 0 0-5zM8 1.5v2M8 12.5v2M1.5 8h2M12.5 8h2M3.4 3.4l1.4 1.4M11.2 11.2l1.4 1.4M3.4 12.6l1.4-1.4M11.2 4.8l1.4-1.4',
  save: 'M2.5 2.5h9l2 2v9h-11zM5 2.5v3.5h5V2.5M4.5 13.5V9h7v4.5',
  refresh: 'M13 3v3.5H9.5M3 13V9.5h3.5M12.4 6.4A5 5 0 0 0 3.6 5M3.6 9.6A5 5 0 0 0 12.4 11',
  plus: 'M8 3v10M3 8h10',
  sparkle: 'M8 1.5 9.4 6.6 14.5 8 9.4 9.4 8 14.5 6.6 9.4 1.5 8 6.6 6.6zM13 1.5v2.5M11.8 2.8h2.5',
  filter: 'M2 3h12L9.5 8.5v4.5l-3-1.5v-3z',
  viz: 'M2.5 13.5h11M4 11V7M7 11V3.5M10 11V6M13 11V9',
  database: 'M3 4c0-1.1 2.2-2 5-2s5 .9 5 2-2.2 2-5 2-5-.9-5-2zM3 4v8c0 1.1 2.2 2 5 2s5-.9 5-2V4M3 8c0 1.1 2.2 2 5 2s5-.9 5-2',
  trash: 'M3 4.5h10M6 4.5V3h4v1.5M4.5 4.5l.7 9h5.6l.7-9',
  user: 'M8 8a2.75 2.75 0 1 0 0-5.5A2.75 2.75 0 0 0 8 8zM2.5 14c.4-2.8 2.7-4.5 5.5-4.5s5.1 1.7 5.5 4.5',
  share: 'M11.5 5.5a2 2 0 1 0 0-4 2 2 0 0 0 0 4zM4.5 10a2 2 0 1 0 0-4 2 2 0 0 0 0 4zM11.5 14.5a2 2 0 1 0 0-4 2 2 0 0 0 0 4zM6.3 7l3.4-1.9M6.3 9l3.4 1.9',
  copy: 'M5.5 5.5h8v8h-8zM10.5 5.5v-3h-8v8h3',
  up: 'M8 13V3M4 7l4-4 4 4',
  down: 'M8 3v10M4 9l4 4 4-4',
  left: 'M13 8H3M7 4 3 8l4 4',
  right: 'M3 8h10M9 4l4 4-4 4',
  close: 'M4 4l8 8M12 4l-8 8',
  check: 'M3 8.5 6.5 12 13 4.5',
  play: 'M5 3v10l8-5z',
  edit: 'M10.5 2.5l3 3-8 8h-3v-3zM9 4l3 3',
  eye: 'M1.5 8S4 3.5 8 3.5 14.5 8 14.5 8 12 12.5 8 12.5 1.5 8 1.5 8zM8 6a2 2 0 1 0 0 4 2 2 0 0 0 0-4z',
  chevronDown: 'M4 6l4 4 4-4',
  folder: 'M1.5 4V12.5h13V5.5H7.5L6 4z',
  braces: 'M6 2.5H5a1.5 1.5 0 0 0-1.5 1.5v2.5L2 8l1.5 1.5V12A1.5 1.5 0 0 0 5 13.5h1M10 2.5h1A1.5 1.5 0 0 1 12.5 4v2.5L14 8l-1.5 1.5V12a1.5 1.5 0 0 1-1.5 1.5h-1',
  chevronRight: 'M6 4l4 4-4 4',
  more: 'M3.5 8h.01M8 8h.01M12.5 8h.01',
  pin: 'M10 1.5 14.5 6l-2 .5-2.5 2.5.5 3-1.5 1.5L6 10.5 2.5 14M5.5 7 9 3.5',
  send: 'M2 8l12-5.5L9.5 14 7.5 9z',
  warning: 'M8 2 14.5 13.5h-13zM8 6.5v3.5M8 11.8v.01',
  plug: 'M5.5 1.5v3.5M10.5 1.5v3.5M3.5 5h9v2.5a4.5 4.5 0 0 1-9 0zM8 12v2.5',
  key: 'M10 2a4 4 0 1 0 0 8 4 4 0 0 0 0-8zM7.2 8.8 2 14v-2.5h2v-2h2',
  page: 'M3.5 1.5h6l3 3v10h-9zM9.5 1.5v3h3',
  info: 'M8 1.5a6.5 6.5 0 1 0 0 13 6.5 6.5 0 0 0 0-13zM8 7v4.5M8 4.8v.01',
  focus: 'M2 5.5V2h3.5M14 5.5V2h-3.5M2 10.5V14h3.5M14 10.5V14h-3.5',
  download: 'M8 2v8.5M4.5 7 8 10.5 11.5 7M2.5 13.5h11',
  upload: 'M8 11V2.5M4.5 6 8 2.5 11.5 6M2.5 13.5h11',
  target: 'M8 1.5v2.5M8 12v2.5M1.5 8H4M12 8h2.5M8 4a4 4 0 1 0 0 8 4 4 0 0 0 0-8z',
  quote: 'M3 7.5h3v4H2.5V8C2.5 5.5 3.5 4 5.5 3.5M9.5 7.5h3v4H9V8c0-2.5 1-4 3-4.5',
  sql: 'M5 4 1.5 8 5 12M11 4l3.5 4-3.5 4M9.5 2.5l-3 11',
  // 視覺效果類型
  bar: 'M2.5 13.5h11M4 12V7M7.5 12V3M11 12V9',
  hbar: 'M2.5 2.5v11M3 4h6M3 7.5h10M3 11h4',
  stacked: 'M2.5 13.5h11M3.5 12V8h3v4M3.5 8V5h3v3M9.5 12V9h3v3M9.5 9V3h3v6',
  line: 'M2 12.5 6 7l3 3 5-6.5',
  area: 'M2 13V9.5L6 5l3 3 5-4.5V13z',
  pie: 'M8 2v6h6A6 6 0 1 1 8 2zM10 1.6A6 6 0 0 1 14.4 6H10z',
  donut: 'M8 2a6 6 0 1 0 6 6M8 5a3 3 0 1 0 3 3M14 8h-3M8 2v3',
  scatter: 'M2.5 2.5v11h11M5 10h.01M7 7h.01M9.5 9h.01M11 5h.01M6 11.5h.01M12.5 7.5h.01',
  kpi: 'M2 3.5h12v9H2zM4.5 9.5l2-3 2 2 3-4',
  table: 'M2.5 3h11v10h-11zM2.5 6h11M2.5 9.5h11M7 3v10',
  palette: 'M8 1.8a6.2 6.2 0 1 0 0 12.4c1 0 1.4-.7 1.1-1.5-.4-.9.1-1.9 1.1-1.9h1.6a2.4 2.4 0 0 0 2.4-2.6A6.1 6.1 0 0 0 8 1.8zM4.6 7.6h.01M6.2 4.8h.01M9.6 4.6h.01M11.6 6.8h.01',
  image: 'M2 3h12v10H2zM2 11l3.5-3.5 3 3 2-2L14 12M10.5 6h.01',
  text: 'M3 3.5h10M8 3.5v9.5M6 13h4',
  heatmap: 'M2.5 2.5h11v11h-11zM2.5 6.2h11M2.5 9.8h11M6.2 2.5v11M9.8 2.5v11M3.5 3.5h1.7v1.7H3.5zM10.8 7.2h1.7v1.7h-1.7zM7.2 10.8h1.7v1.7H7.2z',
  gantt: 'M2.5 2.5v11h11M4.5 4.5h4M6.5 7.5h5M5.5 10.5h3',
  gauge: 'M2 11.5a6 6 0 0 1 12 0M8 11.5l3-4M4 11.5h1M11 11.5h1',
  barlist: 'M2.5 3.5h4M2.5 5.5h11M2.5 8.5h3M2.5 10.5h8M2.5 13.5h6',
  'align-left': 'M2 4h12M2 7h8M2 10h12M2 13h8',
  'align-center': 'M2 4h12M4 7h8M2 10h12M4 13h8',
  'align-right': 'M2 4h12M6 7h8M2 10h12M6 13h8',
  html: 'M5.5 4.5 2 8l3.5 3.5M10.5 4.5 14 8l-3.5 3.5M9 3 7 13',
  slicer: 'M2.5 3h11v10h-11zM4.5 5.5h1M7 5.5h4.5M4.5 8h1M7 8h4.5M4.5 10.5h1M7 10.5h4.5',
  tiles: 'M1.5 6h3.5v4H1.5zM6.25 6h3.5v4h-3.5zM11 6h3.5v4H11z',
  dropdown: 'M2 5h12v6H2zM9.5 7.25l1.5 1.5 1.5-1.5',
  tableau: 'M8 1.5v4M6 3.5h4M8 10.5v4M6 12.5h4M3 6v4M1 8h4M13 6v4M11 8h4M8 6.5v3M6.5 8h3',
  google: 'M13.5 8.2H8v2.2h3.1A3.5 3.5 0 1 1 10.5 5L12 3.5A5.5 5.5 0 1 0 13.5 8.2z',
  mcp: 'M3 5.5 8 2.5l5 3v5l-5 3-5-3zM8 8.5v5M3 5.5l5 3 5-3',
}

const d = () => paths[props.name] ?? paths.info
</script>

<template>
  <svg :width="size" :height="size" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.3"
       stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" class="icon">
    <path :d="d()" />
  </svg>
</template>

<style scoped>
.icon { flex-shrink: 0; display: inline-block; vertical-align: middle; }
</style>
