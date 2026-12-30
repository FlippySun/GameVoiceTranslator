import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// 输出给 WPF 里的 WebView2 用：固定文件名（旧文件不会在安装目录里越积越多）
export default defineConfig({
  plugins: [react()],
  base: "./",
  build: {
    outDir: "dist",
    emptyOutDir: true,
    chunkSizeWarningLimit: 2000,
    rollupOptions: {
      output: {
        entryFileNames: "assets/[name].js",
        chunkFileNames: "assets/[name].js",
        assetFileNames: "assets/[name][extname]",
      },
    },
  },
});
