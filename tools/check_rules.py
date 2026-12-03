#!/usr/bin/env python3
"""Check .rules files against grammar/rules.ebnf.

The checker reads the EBNF file and interprets its syntactic productions
directly, so a pass means the file conforms to the grammar as written.

Lexical productions (Identifier, String, Integer, CodeBlock, Comment and the
template productions) are implemented by hand in `lex`, following their
definitions in the grammar. Static semantics are not checked.

Usage: tools/check_rules.py [--grammar PATH] FILE...
Exit status: 0 when every file parses unambiguously, 1 otherwise.
"""

import argparse
import re
import sys
from collections import defaultdict
from pathlib import Path

# Productions implemented by the hand-written lexer, not interpreted.
LEXICAL = {
    "Identifier", "IdentStart", "IdentPart", "RuleId", "String", "Escape",
    "Integer", "CodeBlock", "Comment", "TemplateText", "TemplateChar", "Hole",
    "Todo", "NEWLINE", "INDENT", "DEDENT",
}
# Lexical productions the syntactic grammar refers to, and the token kind each matches.
TERMINALS = {"Identifier": "ident", "RuleId": "ident", "String": "string",
             "Integer": "int", "CodeBlock": "code", "NEWLINE": "newline",
             "INDENT": "indent", "DEDENT": "dedent"}
RULE_ID = re.compile(r"^[A-Z][A-Z0-9]*[0-9]$")
WORD = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*$")
COUNT_CAP = 1000


# --------------------------------------------------------------------------
# EBNF reader
# --------------------------------------------------------------------------

def read_ebnf(text):
    """Return {name: expr}. expr is a tuple tree: alt, seq, opt, star, plus, lit, ref, cls."""
    toks = []
    i, n = 0, len(text)
    while i < n:
        c = text[i]
        if c.isspace():
            i += 1
        elif text.startswith("/*", i):
            end = text.find("*/", i + 2)
            if end < 0:
                raise SystemExit("grammar: unterminated comment")
            i = end + 2
        elif text.startswith("::=", i):
            toks.append(("def", "::=")); i += 3
        elif c in "'\"":
            end = text.find(c, i + 1)
            toks.append(("lit", text[i + 1:end])); i = end + 1
        elif c == "[":
            end = text.find("]", i + 1)
            toks.append(("cls", text[i:end + 1])); i = end + 1
        elif c == "#":
            m = re.match(r"#x[0-9A-Fa-f]+", text[i:])
            toks.append(("cls", m.group(0))); i += len(m.group(0))
        elif c in "|()?*+":
            toks.append((c, c)); i += 1
        else:
            m = re.match(r"[A-Za-z][A-Za-z0-9_]*", text[i:])
            if not m:
                raise SystemExit(f"grammar: unexpected {c!r} at offset {i}")
            toks.append(("name", m.group(0))); i += len(m.group(0))

    # Split into productions: NAME '::=' body, up to the next NAME '::='.
    prods, starts = {}, [k for k in range(len(toks) - 1)
                         if toks[k][0] == "name" and toks[k + 1][0] == "def"]
    for idx, k in enumerate(starts):
        end = starts[idx + 1] if idx + 1 < len(starts) else len(toks)
        name = toks[k][1]
        if name in prods:
            raise SystemExit(f"grammar: {name} defined twice")
        prods[name] = _parse_expr(toks[k + 2:end], name)
    return prods


def _parse_expr(toks, name):
    pos = 0

    def alt():
        nonlocal pos
        options = [seq()]
        while pos < len(toks) and toks[pos][0] == "|":
            pos += 1
            options.append(seq())
        return options[0] if len(options) == 1 else ("alt", options)

    def seq():
        nonlocal pos
        items = []
        while pos < len(toks) and toks[pos][0] not in ("|", ")"):
            items.append(postfix())
        return items[0] if len(items) == 1 else ("seq", items)

    def postfix():
        nonlocal pos
        node = atom()
        while pos < len(toks) and toks[pos][0] in "?*+":
            node = ({"?": "opt", "*": "star", "+": "plus"}[toks[pos][0]], node)
            pos += 1
        return node

    def atom():
        nonlocal pos
        kind, val = toks[pos]
        pos += 1
        if kind == "(":
            node = alt()
            if pos >= len(toks) or toks[pos][0] != ")":
                raise SystemExit(f"grammar: unbalanced parentheses in {name}")
            pos += 1
            return node
        if kind == "lit":
            return ("lit", val)
        if kind == "name":
            return ("ref", val)
        if kind == "cls":
            return ("cls", val)
        raise SystemExit(f"grammar: unexpected {val!r} in {name}")

    node = alt()
    if pos != len(toks):
        raise SystemExit(f"grammar: trailing tokens in {name}")
    return node


def reachable(prods, start):
    seen, todo = set(), [start]
    while todo:
        name = todo.pop()
        if name in seen or name in LEXICAL:
            continue
        seen.add(name)
        if name not in prods:
            continue
        stack = [prods[name]]
        while stack:
            node = stack.pop()
            if node[0] == "ref":
                todo.append(node[1])
            elif node[0] in ("alt", "seq"):
                stack.extend(node[1])
            elif node[0] in ("opt", "star", "plus"):
                stack.append(node[1])
    return seen


def literals(prods, names):
    out = set()
    for name in names:
        stack = [prods[name]]
        while stack:
            node = stack.pop()
            if node[0] == "lit":
                out.add(node[1])
            elif node[0] in ("alt", "seq"):
                stack.extend(node[1])
            elif node[0] in ("opt", "star", "plus"):
                stack.append(node[1])
    return out


# --------------------------------------------------------------------------
# Lexer for .rules files (follows the Lexical grammar section)
# --------------------------------------------------------------------------

class Token:
    def __init__(self, kind, value, line, col, end_line=None):
        self.kind, self.value, self.line, self.col = kind, value, line, col
        self.end_line = line if end_line is None else end_line

    def __repr__(self):
        return f"{self.kind}:{self.value!r}@{self.line}:{self.col}"


def lex(text, keywords, punct):
    toks, i, n = [], 0, len(text)
    line_starts = [0] + [m.end() for m in re.finditer("\n", text)]

    def where(off):
        lo, hi = 0, len(line_starts) - 1
        while lo < hi:
            mid = (lo + hi + 1) // 2
            if line_starts[mid] <= off:
                lo = mid
            else:
                hi = mid - 1
        return lo + 1, off - line_starts[lo] + 1

    while i < n:
        c = text[i]
        if c.isspace():
            i += 1
        elif text.startswith("//", i):
            j = text.find("\n", i)
            i = n if j < 0 else j
        elif text.startswith("/*", i):
            j = text.find("*/", i + 2)
            if j < 0:
                raise LexError("unterminated comment", *where(i))
            i = j + 2
        elif text.startswith("```", i):
            start = i
            j = text.find("\n", i)
            info = text[i + 3:j].strip()
            if info not in ("", "csharp", "cs"):
                raise LexError(f"unexpected code block info string {info!r}", *where(i))
            k = j + 1
            while True:
                if k >= n:
                    raise LexError("unterminated code block", *where(start))
                e = text.find("\n", k)
                e = n if e < 0 else e
                if text[k:e].strip() == "```":
                    break
                k = e + 1
            i = text.find("```", k) + 3
            toks.append(Token("code", text[j + 1:k], *where(start), end_line=where(i)[0]))
        elif c == '"':
            start, j = i, i + 1
            while True:
                if j >= n or text[j] == "\n":
                    raise LexError("unterminated string", *where(start))
                if text[j] == "\\":
                    if j + 1 >= n or text[j + 1] not in '"\\nt':
                        raise LexError("invalid escape in string", *where(j))
                    j += 2
                    continue
                if text[j] == '"':
                    break
                j += 1
            toks.append(Token("string", text[i + 1:j], *where(start)))
            i = j + 1
        elif c.isdigit():
            m = re.match(r"[0-9]+", text[i:])
            toks.append(Token("int", m.group(0), *where(i)))
            i += len(m.group(0))
        elif c == "@" or c == "_" or c.isalpha():
            m = re.match(r"@?[^\W\d][\w]*", text[i:])
            if not m:
                raise LexError("invalid identifier", *where(i))
            word = m.group(0)
            if word.startswith("@"):
                toks.append(Token("ident", word[1:], *where(i)))
            elif word in keywords:
                toks.append(Token("kw", word, *where(i)))
            else:
                toks.append(Token("ident", word, *where(i)))
            i += len(word)
        else:
            p = next((p for p in punct if text.startswith(p, i)), None)
            if p is None:
                raise LexError(f"unexpected character {c!r}", *where(i))
            toks.append(Token("punct", p, *where(i)))
            i += len(p)
    return layout(toks, text, line_starts)


def layout(toks, text, line_starts):
    """Insert NEWLINE, INDENT and DEDENT tokens, as the grammar's Layout section says."""
    out, stack, depth, prev = [], [0], 0, None
    for t in toks:
        if prev is not None and depth == 0 and t.line > prev.end_line:
            ws = text[line_starts[t.line - 1]:line_starts[t.line - 1] + t.col - 1]
            if "\t" in ws:
                raise LexError("indent with spaces, not tabs", t.line, t.col)
            indent = t.col - 1
            if indent > stack[-1]:
                stack.append(indent)
                out.append(Token("indent", "INDENT", t.line, t.col))
            else:
                while indent < stack[-1]:
                    stack.pop()
                    out.append(Token("dedent", "DEDENT", t.line, t.col))
                if indent != stack[-1]:
                    raise LexError("indentation matches no enclosing line", t.line, t.col)
                out.append(Token("newline", "NEWLINE", t.line, t.col))
        elif prev is None and t.col != 1:
            raise LexError("the first line must not be indented", t.line, t.col)
        if t.kind == "punct" and t.value == "(":
            depth += 1
        elif t.kind == "punct" and t.value == ")":
            depth = max(0, depth - 1)
        out.append(t)
        prev = t
    end_line = text.count("\n") + 1
    out.extend(Token("dedent", "DEDENT", end_line, 1) for _ in stack[1:])
    return out


class LexError(Exception):
    def __init__(self, msg, line, col):
        super().__init__(msg)
        self.line, self.col = line, col


# --------------------------------------------------------------------------
# Parser: interprets the grammar; counts derivations to detect ambiguity
# --------------------------------------------------------------------------

class Parser:
    def __init__(self, prods, toks):
        self.prods, self.toks = prods, toks
        self.memo = {}
        self.far, self.expected = -1, set()

    def fail(self, pos, what):
        if pos > self.far:
            self.far, self.expected = pos, {what}
        elif pos == self.far:
            self.expected.add(what)

    def parse(self, node, pos):
        """Return {end_position: derivation_count}."""
        kind = node[0]
        if kind == "lit":
            t = self.toks[pos] if pos < len(self.toks) else None
            if t and t.kind in ("kw", "punct") and t.value == node[1]:
                return {pos + 1: 1}
            self.fail(pos, repr(node[1]))
            return {}
        if kind == "ref":
            name = node[1]
            if name in TERMINALS:
                t = self.toks[pos] if pos < len(self.toks) else None
                ok = t and t.kind == TERMINALS[name]
                if ok and name == "RuleId":
                    ok = bool(RULE_ID.match(t.value))
                if ok:
                    return {pos + 1: 1}
                self.fail(pos, name)
                return {}
            key = (name, pos)
            if key not in self.memo:
                self.memo[key] = {}  # no left recursion in this grammar
                self.memo[key] = self.parse(self.prods[name], pos)
            return self.memo[key]
        if kind == "alt":
            out = defaultdict(int)
            for option in node[1]:
                for e, c in self.parse(option, pos).items():
                    out[e] = min(COUNT_CAP, out[e] + c)
            return dict(out)
        if kind == "seq":
            cur = {pos: 1}
            for item in node[1]:
                nxt = defaultdict(int)
                for p, c in cur.items():
                    for e, c2 in self.parse(item, p).items():
                        nxt[e] = min(COUNT_CAP, nxt[e] + c * c2)
                cur = dict(nxt)
                if not cur:
                    break
            return cur
        if kind == "opt":
            out = defaultdict(int, {pos: 1})
            for e, c in self.parse(node[1], pos).items():
                out[e] = min(COUNT_CAP, out[e] + c)
            return dict(out)
        if kind in ("star", "plus"):
            counts = defaultdict(int)
            if kind == "star":
                counts[pos] = 1
            first = self.parse(node[1], pos)
            for e, c in first.items():
                if e > pos:
                    counts[e] = min(COUNT_CAP, counts[e] + c)
            done = set()
            while True:
                pending = sorted(p for p in counts if p not in done and p > pos)
                if not pending:
                    break
                p = pending[0]
                done.add(p)
                for e, c in self.parse(node[1], p).items():
                    if e > p:
                        counts[e] = min(COUNT_CAP, counts[e] + counts[p] * c)
            return dict(counts)
        if kind == "cls":
            raise SystemExit(f"grammar: character class {node[1]} in a syntactic production")
        raise SystemExit(f"grammar: unknown node {kind}")

    def ambiguities(self):
        """Smallest (name, start, end) spans with more than one derivation."""
        spans = defaultdict(list)
        for (name, start), ends in self.memo.items():
            for end, count in ends.items():
                if count > 1:
                    spans[(start, end)].append(name)
        result, taken = [], []
        for (start, end) in sorted(spans, key=lambda s: s[1] - s[0]):
            if any(s >= start and e <= end for s, e in taken):
                continue
            taken.append((start, end))
            result.append((start, end, sorted(spans[(start, end)])))
        return result


# --------------------------------------------------------------------------

def check(path, prods, keywords, punct):
    text = Path(path).read_text(encoding="utf-8")
    try:
        toks = lex(text, keywords, punct)
    except LexError as e:
        print(f"{path}:{e.line}:{e.col}: lexical error: {e}")
        return False

    parser = Parser(prods, toks)
    ends = parser.parse(("ref", "File"), 0)
    count = ends.get(len(toks), 0)
    if count == 0:
        if parser.far < len(toks):
            t = toks[parser.far]
            got, line, col = f"{t.kind} {t.value!r}", t.line, t.col
        else:
            got, line, col = "end of file", text.count("\n") + 1, 1
        exp = ", ".join(sorted(parser.expected))
        print(f"{path}:{line}:{col}: syntax error: got {got}; expected one of: {exp}")
        return False
    if count == 1:
        print(f"{path}: ok ({len(toks)} tokens)")
        return True

    print(f"{path}: parses, but ambiguously ({'>=' if count >= COUNT_CAP else ''}{count} derivations)")
    for start, end, names in parser.ambiguities():
        t0, t1 = toks[start], toks[end - 1]
        span = " ".join(t.value if t.kind != "code" else "```...```" for t in toks[start:end])
        print(f"  {path}:{t0.line}:{t0.col}-{t1.line}:{t1.col}: {', '.join(names)}: {span}")
    return False


def main():
    root = Path(__file__).resolve().parent.parent
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--grammar", default=root / "grammar" / "rules.ebnf")
    ap.add_argument("files", nargs="+")
    args = ap.parse_args()

    prods = read_ebnf(Path(args.grammar).read_text(encoding="utf-8"))
    syntactic = reachable(prods, "File")
    undefined = sorted(n for n in syntactic if n not in prods)
    if undefined:
        raise SystemExit(f"grammar: undefined productions: {', '.join(undefined)}")
    unused = sorted(set(prods) - syntactic - LEXICAL)
    if unused:
        print(f"grammar: note: unreachable productions: {', '.join(unused)}")

    lits = literals(prods, syntactic)
    keywords = {l for l in lits if WORD.match(l)}
    punct = {l for l in lits if not WORD.match(l)}
    # Longest first, so `**` lexes as one token.
    punct = sorted(punct, key=len, reverse=True)

    ok = all([check(f, prods, keywords, punct) for f in args.files])
    sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
