/** @type {import('tailwindcss').Config} */
export default {
  content: ['./index.html', './src/**/*.{ts,tsx}'],
  theme: {
    extend: {
      colors: {
        obsidian: '#0B0D12',
        surface: '#141822',
        card: '#1B2030',
        accent: '#6366F1',
        accentGlow: '#818CF8'
      }
    }
  },
  plugins: []
};
