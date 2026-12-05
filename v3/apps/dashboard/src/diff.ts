// Word-level diff (LCS) for the Forge side-by-side view. Inputs are short, so O(n*m) is fine.
export type Part = { text: string; kind: 'same' | 'add' | 'del' };

export function wordDiff(a: string, b: string): { left: Part[]; right: Part[] } {
  const ta = a.split(/(\s+)/).filter((x) => x.length > 0);
  const tb = b.split(/(\s+)/).filter((x) => x.length > 0);
  if (ta.length * tb.length > 400_000) return { left: [{ text: a, kind: 'del' }], right: [{ text: b, kind: 'add' }] };
  const n = ta.length, m = tb.length;
  const dp = Array.from({ length: n + 1 }, () => new Uint32Array(m + 1));
  for (let i = n - 1; i >= 0; i--) for (let j = m - 1; j >= 0; j--) dp[i][j] = ta[i] === tb[j] ? dp[i + 1][j + 1] + 1 : Math.max(dp[i + 1][j], dp[i][j + 1]);
  const left: Part[] = [], right: Part[] = [];
  let i = 0, j = 0;
  while (i < n && j < m) {
    if (ta[i] === tb[j]) { left.push({ text: ta[i], kind: 'same' }); right.push({ text: tb[j], kind: 'same' }); i++; j++; }
    else if (dp[i + 1][j] >= dp[i][j + 1]) left.push({ text: ta[i++], kind: 'del' });
    else right.push({ text: tb[j++], kind: 'add' });
  }
  while (i < n) left.push({ text: ta[i++], kind: 'del' });
  while (j < m) right.push({ text: tb[j++], kind: 'add' });
  return { left, right };
}
