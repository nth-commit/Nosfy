// The lexer's tokens and token kinds are the ones NosfyLexer generates from nosfy.ebnf. MiniDsl
// writes the types the stages share into the generated classes: spans and problems into
// NosfyLexer, and Bound into NosfyCompiler, whose members the files see by name.
global using Token = Nosfy.Compiler.Language.NosfyLexer.Token;
global using TokenKind = Nosfy.Compiler.Language.NosfyLexer.TokenKind;
global using Span = Nosfy.Compiler.Language.NosfyLexer.Span;
global using Problem = Nosfy.Compiler.Language.NosfyLexer.Problem;
global using Stage = Nosfy.Compiler.Language.NosfyLexer.Stage;
global using static Nosfy.Compiler.Language.NosfyCompiler;
