import { defineConfig } from 'tsdown'

export default defineConfig({
  entry: ['./src/index.ts', './src/providers/local/sherpaw-transcription/models.ts'],
  sourcemap: true,
  // xsschema is imported for its JsonSchema type only, so the bundle has no
  // runtime import of it; keep it as a dependency for the published types.
  unused: { ignore: ['xsschema'] },
})
