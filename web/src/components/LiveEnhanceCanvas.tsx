import React, { useEffect, useRef } from 'react';

interface LiveEnhanceCanvasProps {
  videoRef: React.RefObject<HTMLVideoElement | null>;
  enabled: boolean;
  strength?: number; // 0.0 to 1.0
}

const VERT_SRC = `#version 300 es
in vec2 a_pos;
out vec2 v_uv;
void main() {
  v_uv = vec2(a_pos.x * 0.5 + 0.5, 0.5 - a_pos.y * 0.5);
  gl_Position = vec4(a_pos, 0.0, 1.0);
}`;

// Contrast-Adaptive Sharpening (CAS) + subtle anime line contrast enhancement
const FRAG_SRC = `#version 300 es
precision highp float;
uniform sampler2D u_tex;
uniform vec2 u_texel;
uniform float u_strength;
in vec2 v_uv;
out vec4 outColor;

float luma(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }

void main() {
  vec3 c  = texture(u_tex, v_uv).rgb;
  vec3 n  = texture(u_tex, v_uv + vec2(0.0, -u_texel.y)).rgb;
  vec3 s  = texture(u_tex, v_uv + vec2(0.0,  u_texel.y)).rgb;
  vec3 e  = texture(u_tex, v_uv + vec2( u_texel.x, 0.0)).rgb;
  vec3 w  = texture(u_tex, v_uv + vec2(-u_texel.x, 0.0)).rgb;

  vec3 minRgb = min(c, min(min(n, s), min(e, w)));
  vec3 maxRgb = max(c, max(max(n, s), max(e, w)));

  // Adaptive weight avoids ringing on already high-contrast edges
  vec3 amp = clamp(min(minRgb, 1.0 - maxRgb) / max(maxRgb, vec3(0.0001)), 0.0, 1.0);
  vec3 weight = -sqrt(amp) * mix(0.08, 0.22, u_strength);
  vec3 sharpened = (c + (n + s + e + w) * weight) / (1.0 + 4.0 * weight);

  // Subtle dark-line crispness for anime/film clarity
  float edge = abs(luma(n) - luma(s)) + abs(luma(e) - luma(w));
  sharpened = clamp(sharpened - vec3(edge * 0.04 * u_strength), 0.0, 1.0);

  outColor = vec4(sharpened, 1.0);
}`;

export const LiveEnhanceCanvas: React.FC<LiveEnhanceCanvasProps> = ({ videoRef, enabled, strength = 0.75 }) => {
  const canvasRef = useRef<HTMLCanvasElement | null>(null);

  useEffect(() => {
    if (!enabled) return;
    const canvas = canvasRef.current;
    const video = videoRef.current;
    if (!canvas || !video) return;

    const gl = canvas.getContext('webgl2', { antialias: false, alpha: false });
    if (!gl) return;

    const compile = (type: number, src: string) => {
      const s = gl.createShader(type)!;
      gl.shaderSource(s, src);
      gl.compileShader(s);
      return s;
    };

    const prog = gl.createProgram()!;
    gl.attachShader(prog, compile(gl.VERTEX_SHADER, VERT_SRC));
    gl.attachShader(prog, compile(gl.FRAGMENT_SHADER, FRAG_SRC));
    gl.linkProgram(prog);
    gl.useProgram(prog);

    const buf = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, buf);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);
    const posLoc = gl.getAttribLocation(prog, 'a_pos');
    gl.enableVertexAttribArray(posLoc);
    gl.vertexAttribPointer(posLoc, 2, gl.FLOAT, false, 0, 0);

    const tex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, tex);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);

    const texelLoc = gl.getUniformLocation(prog, 'u_texel');
    const strengthLoc = gl.getUniformLocation(prog, 'u_strength');

    let rafId = 0;
    const render = () => {
      if (video.readyState >= 2 && video.videoWidth > 0) {
        const w = Math.min(video.clientWidth * window.devicePixelRatio, 3840) || video.videoWidth;
        const h = Math.min(video.clientHeight * window.devicePixelRatio, 2160) || video.videoHeight;
        if (canvas.width !== Math.round(w) || canvas.height !== Math.round(h)) {
          canvas.width = Math.round(w);
          canvas.height = Math.round(h);
          gl.viewport(0, 0, canvas.width, canvas.height);
        }

        // Preserve aspect ratio letterbox inside canvas
        const vidAspect = video.videoWidth / video.videoHeight;
        const canAspect = canvas.width / canvas.height;
        let vw = canvas.width, vh = canvas.height, vx = 0, vy = 0;
        if (vidAspect > canAspect) {
          vh = Math.round(canvas.width / vidAspect);
          vy = Math.round((canvas.height - vh) / 2);
        } else {
          vw = Math.round(canvas.height * vidAspect);
          vx = Math.round((canvas.width - vw) / 2);
        }

        gl.viewport(0, 0, canvas.width, canvas.height);
        gl.clearColor(0, 0, 0, 1);
        gl.clear(gl.COLOR_BUFFER_BIT);
        gl.viewport(vx, vy, vw, vh);

        gl.bindTexture(gl.TEXTURE_2D, tex);
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, video);
        gl.uniform2f(texelLoc, 1.0 / video.videoWidth, 1.0 / video.videoHeight);
        gl.uniform1f(strengthLoc, strength);
        gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
      }
      rafId = requestAnimationFrame(render);
    };

    rafId = requestAnimationFrame(render);
    return () => {
      cancelAnimationFrame(rafId);
      gl.deleteTexture(tex);
      gl.deleteBuffer(buf);
      gl.deleteProgram(prog);
    };
  }, [enabled, strength, videoRef]);

  if (!enabled) return null;

  return (
    <canvas
      ref={canvasRef}
      className="pointer-events-none absolute inset-0 h-full w-full"
    />
  );
};
