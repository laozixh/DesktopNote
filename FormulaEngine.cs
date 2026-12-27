using System;
using System.Collections.Generic;
using System.Globalization;

namespace DesktopNote
{
    /// <summary>
    /// Small spreadsheet-like formula evaluator supporting rate variables, arithmetic,
    /// comparisons and common Excel functions. Errors use Excel-style codes.
    /// </summary>
    internal static class FormulaEngine
    {
        private static readonly Dictionary<string, double> EmptyVariables = new Dictionary<string, double>();

        internal static bool TryEvaluate(string formula, IDictionary<string, double> variables, out double value, out string error)
        {
            value = 0;
            error = null;
            if (formula == null) {
                error = "#EMPTY";
                return false;
            }
            string text = formula.Trim();
            if (text.StartsWith("=", StringComparison.Ordinal)) text = text.Substring(1).Trim();
            if (text.Length == 0) {
                error = "#EMPTY";
                return false;
            }
            try {
                var parser = new Parser(text);
                Node node = parser.Parse();
                value = node.Eval(variables ?? EmptyVariables);
                if (double.IsNaN(value) || double.IsInfinity(value)) {
                    error = "#NUM!";
                    return false;
                }
                return true;
            }
            catch (FormulaException ex) {
                error = ex.Code;
                return false;
            }
            catch (Exception) {
                error = "#SYNTAX";
                return false;
            }
        }

        /// <summary>
        /// Format a result for display: trim trailing zeros, round off floating noise.
        /// </summary>
        internal static string FormatNumber(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "#NUM!";
            if (Math.Abs(v) < 1e-12) v = 0;
            v = Math.Round(v, 10, MidpointRounding.AwayFromZero);
            if (Math.Abs(v) < 1e15)
                return v.ToString("0.##########", CultureInfo.InvariantCulture);
            return v.ToString("0.###############", CultureInfo.InvariantCulture);
        }

        private sealed class FormulaException : Exception
        {
            internal readonly string Code;
            internal FormulaException(string code) : base(code)
            {
                Code = code;
            }
        }

        private enum TokKind
        {
            End, Number, Identifier,
            Plus, Minus, Star, Slash, Caret, Percent,
            LParen, RParen, Comma,
            Eq, Ne, Lt, Gt, Le, Ge,
            ConvertOp,
            Error
        }

        private struct Token
        {
            internal TokKind Kind;
            internal double Number;
            internal string Text;
        }

        private sealed class Scanner
        {
            private readonly string text;
            private int index;

            internal Scanner(string text)
            {
                this.text = text;
                index = 0;
            }

            internal Token Next()
            {
                while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
                if (index >= text.Length) return new Token { Kind = TokKind.End };
                char c = text[index];
                if (c == '.' || char.IsDigit(c)) {
                    int start = index;
                    bool seenDot = false;
                    while (index < text.Length && (char.IsDigit(text[index]) || (text[index] == '.' && !seenDot))) {
                        if (text[index] == '.') seenDot = true;
                        index++;
                    }
                    if (index < text.Length && (text[index] == 'e' || text[index] == 'E')) {
                        int save = index;
                        index++;
                        if (index < text.Length && (text[index] == '+' || text[index] == '-')) index++;
                        int digitsStart = index;
                        while (index < text.Length && char.IsDigit(text[index])) index++;
                        if (index == digitsStart) index = save;
                    }
                    string num = text.Substring(start, index - start);
                    double d;
                    if (!double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                        throw new FormulaException("#VALUE!");
                    return new Token { Kind = TokKind.Number, Number = d, Text = num };
                }
                if (char.IsLetter(c) || c == '_') {
                    if (c == '兑') {
                        index++;
                        return new Token { Kind = TokKind.ConvertOp };
                    }
                    int start = index;
                    index++;
                    while (index < text.Length && (char.IsLetterOrDigit(text[index]) || text[index] == '_') && text[index] != '兑') index++;
                    string word = text.Substring(start, index - start);
                    // "B4EUR兑USA": allow a cell address followed directly by a currency alias.
                    int addressLength = LeadingAddressLength(word);
                    if (addressLength > 0 && addressLength < word.Length && word[addressLength] != '_') {
                        index = start + addressLength;
                        word = word.Substring(0, addressLength);
                    }
                    return new Token { Kind = TokKind.Identifier, Text = word };
                }
                if (c == '#') {
                    int start = index;
                    while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] != '!') index++;
                    if (index < text.Length && text[index] == '!') index++;
                    string errorText = text.Substring(start, index - start);
                    // "#REF!(A1)*2": keep the broken original address inside the #REF! token so it
                    // does not become a live reference again when A1 is re-filled.
                    if (string.Equals(errorText, "#REF!", StringComparison.OrdinalIgnoreCase) &&
                        index < text.Length && text[index] == '(') {
                        int close = text.IndexOf(')', index + 1);
                        if (close > index + 1) index = close + 1;
                    }
                    return new Token { Kind = TokKind.Error, Text = errorText };
                }
                index++;
                switch (c) {
                    case '+': return new Token { Kind = TokKind.Plus };
                    case '-': return new Token { Kind = TokKind.Minus };
                    case '*': return new Token { Kind = TokKind.Star };
                    case '/': return new Token { Kind = TokKind.Slash };
                    case '^': return new Token { Kind = TokKind.Caret };
                    case '(': return new Token { Kind = TokKind.LParen };
                    case ')': return new Token { Kind = TokKind.RParen };
                    case ',': return new Token { Kind = TokKind.Comma };
                    case ';': return new Token { Kind = TokKind.Comma };
                    case '%': return new Token { Kind = TokKind.Percent };
                    case '=':
                        if (index < text.Length && text[index] == '=') index++;
                        return new Token { Kind = TokKind.Eq };
                    case '<':
                        if (index < text.Length && text[index] == '=') { index++; return new Token { Kind = TokKind.Le }; }
                        if (index < text.Length && text[index] == '>') { index++; return new Token { Kind = TokKind.Ne }; }
                        return new Token { Kind = TokKind.Lt };
                    case '>':
                        if (index < text.Length && text[index] == '=') { index++; return new Token { Kind = TokKind.Ge }; }
                        return new Token { Kind = TokKind.Gt };
                    case '!':
                        if (index < text.Length && text[index] == '=') { index++; return new Token { Kind = TokKind.Ne }; }
                        break;
                }
                throw new FormulaException("#SYNTAX");
            }

            private static int LeadingAddressLength(string word)
            {
                int i = 0;
                while (i < word.Length && i < 3 && IsAsciiLetter(word[i])) i++;
                if (i == 0) return 0;
                int digitStart = i;
                while (i < word.Length && word[i] >= '0' && word[i] <= '9') i++;
                if (i == digitStart) return 0;
                return i;
            }

            private static bool IsAsciiLetter(char c)
            {
                return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
            }
        }

        private abstract class Node
        {
            internal abstract double Eval(IDictionary<string, double> vars);
        }

        private sealed class NumberNode : Node
        {
            private readonly double value;
            internal NumberNode(double value) { this.value = value; }
            internal override double Eval(IDictionary<string, double> vars) { return value; }
        }

        private sealed class VariableNode : Node
        {
            private readonly string name;
            internal VariableNode(string name) { this.name = name; }
            internal override double Eval(IDictionary<string, double> vars)
            {
                if (string.Equals(name, "TRUE", StringComparison.OrdinalIgnoreCase)) return 1;
                if (string.Equals(name, "FALSE", StringComparison.OrdinalIgnoreCase)) return 0;
                return Lookup(vars, name);
            }
        }

        private sealed class ErrorNode : Node
        {
            private readonly string code;
            internal ErrorNode(string code) { this.code = code; }
            internal override double Eval(IDictionary<string, double> vars)
            {
                throw new FormulaException(code);
            }
        }

        private static double Lookup(IDictionary<string, double> vars, string name)
        {
            double v;
            if (vars.TryGetValue(name, out v)) return v;
            if (vars.Count > 0) {
                foreach (var kv in vars)
                    if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            }
            throw new FormulaException("#NAME?");
        }

        /// <summary>
        /// Postfix currency conversion: "A1 EUR兑 USA" = A1 * rate(EUR) / rate(USA).
        /// Rates are looked up in the formula variables (live feed aliases, note/settings overrides, cells).
        /// </summary>
        private sealed class ConversionNode : Node
        {
            private readonly Node amount;
            private readonly string fromCurrency;
            private readonly string toCurrency;
            internal ConversionNode(Node amount, string fromCurrency, string toCurrency)
            {
                this.amount = amount;
                this.fromCurrency = fromCurrency;
                this.toCurrency = toCurrency;
            }
            internal override double Eval(IDictionary<string, double> vars)
            {
                double value = amount.Eval(vars);
                double fromRate = Lookup(vars, fromCurrency);
                double toRate = Lookup(vars, toCurrency);
                if (fromRate <= 0 || toRate <= 0) throw new FormulaException("#VALUE!");
                return value * fromRate / toRate;
            }
        }

        private sealed class UnaryNode : Node
        {
            private readonly bool negate;
            private readonly Node operand;
            internal UnaryNode(bool negate, Node operand)
            {
                this.negate = negate;
                this.operand = operand;
            }
            internal override double Eval(IDictionary<string, double> vars)
            {
                double v = operand.Eval(vars);
                return negate ? -v : v;
            }
        }

        private sealed class PercentNode : Node
        {
            private readonly Node operand;
            internal PercentNode(Node operand) { this.operand = operand; }
            internal override double Eval(IDictionary<string, double> vars)
            {
                return operand.Eval(vars) / 100.0;
            }
        }

        private sealed class BinaryNode : Node
        {
            private readonly TokKind op;
            private readonly Node left;
            private readonly Node right;

            internal BinaryNode(TokKind op, Node left, Node right)
            {
                this.op = op;
                this.left = left;
                this.right = right;
            }

            internal override double Eval(IDictionary<string, double> vars)
            {
                double a = left.Eval(vars);
                double b = right.Eval(vars);
                switch (op) {
                    case TokKind.Plus: return a + b;
                    case TokKind.Minus: return a - b;
                    case TokKind.Star: return a * b;
                    case TokKind.Slash:
                        if (b == 0) throw new FormulaException("#DIV/0!");
                        return a / b;
                    case TokKind.Caret: return Math.Pow(a, b);
                    case TokKind.Eq: return Eq(a, b) ? 1 : 0;
                    case TokKind.Ne: return Eq(a, b) ? 0 : 1;
                    case TokKind.Lt: return (a < b && !Eq(a, b)) ? 1 : 0;
                    case TokKind.Gt: return (a > b && !Eq(a, b)) ? 1 : 0;
                    case TokKind.Le: return (a < b || Eq(a, b)) ? 1 : 0;
                    case TokKind.Ge: return (a > b || Eq(a, b)) ? 1 : 0;
                }
                throw new FormulaException("#SYNTAX");
            }

            private static bool Eq(double a, double b)
            {
                return Math.Abs(a - b) <= 1e-9 * Math.Max(1.0, Math.Max(Math.Abs(a), Math.Abs(b)));
            }
        }

        private sealed class FunctionNode : Node
        {
            private readonly string name;
            private readonly List<Node> args;

            internal FunctionNode(string name, List<Node> args)
            {
                this.name = name;
                this.args = args;
            }

            internal override double Eval(IDictionary<string, double> vars)
            {
                string fn = name.ToUpperInvariant();
                if (fn == "IF") {
                    if (args.Count < 2 || args.Count > 3) throw new FormulaException("#VALUE!");
                    bool cond = args[0].Eval(vars) != 0;
                    if (cond) return args[1].Eval(vars);
                    return args.Count == 3 ? args[2].Eval(vars) : 0;
                }
                if (fn == "AND" || fn == "OR") {
                    if (args.Count == 0) throw new FormulaException("#VALUE!");
                    foreach (Node arg in args) {
                        bool v = arg.Eval(vars) != 0;
                        if (fn == "AND") { if (!v) return 0; }
                        else { if (v) return 1; }
                    }
                    return fn == "AND" ? 1 : 0;
                }
                if (fn == "NOT") {
                    if (args.Count != 1) throw new FormulaException("#VALUE!");
                    return args[0].Eval(vars) == 0 ? 1 : 0;
                }
                if (fn == "TRUE" || fn == "FALSE") {
                    if (args.Count != 0) throw new FormulaException("#VALUE!");
                    return fn == "TRUE" ? 1 : 0;
                }
                if (fn == "PI") {
                    if (args.Count != 0) throw new FormulaException("#VALUE!");
                    return Math.PI;
                }

                var vals = new List<double>();
                foreach (Node arg in args) vals.Add(arg.Eval(vars));

                switch (fn) {
                    case "SUM": {
                        double s = 0;
                        foreach (double v in vals) s += v;
                        return s;
                    }
                    case "AVERAGE":
                    case "AVG": {
                        if (vals.Count == 0) throw new FormulaException("#DIV/0!");
                        double s = 0;
                        foreach (double v in vals) s += v;
                        return s / vals.Count;
                    }
                    case "COUNT": return vals.Count;
                    case "PRODUCT": {
                        double p = 1;
                        foreach (double v in vals) p *= v;
                        return p;
                    }
                    case "MIN": {
                        if (vals.Count == 0) throw new FormulaException("#VALUE!");
                        double m = vals[0];
                        foreach (double v in vals) if (v < m) m = v;
                        return m;
                    }
                    case "MAX": {
                        if (vals.Count == 0) throw new FormulaException("#VALUE!");
                        double m = vals[0];
                        foreach (double v in vals) if (v > m) m = v;
                        return m;
                    }
                    case "ABS": return Math.Abs(One(vals, fn));
                    case "INT": return Math.Floor(One(vals, fn));
                    case "TRUNC": return Math.Truncate(One(vals, fn));
                    case "SIGN": {
                        double v = One(vals, fn);
                        return v > 0 ? 1 : (v < 0 ? -1 : 0);
                    }
                    case "SQRT": {
                        double v = One(vals, fn);
                        if (v < 0) throw new FormulaException("#NUM!");
                        return Math.Sqrt(v);
                    }
                    case "EXP": return Math.Exp(One(vals, fn));
                    case "LN": {
                        double v = One(vals, fn);
                        if (v <= 0) throw new FormulaException("#NUM!");
                        return Math.Log(v);
                    }
                    case "LOG10": {
                        double v = One(vals, fn);
                        if (v <= 0) throw new FormulaException("#NUM!");
                        return Math.Log10(v);
                    }
                    case "LOG": {
                        Need(vals, fn, 1, 2);
                        double v = vals[0];
                        if (v <= 0) throw new FormulaException("#NUM!");
                        if (vals.Count == 1) return Math.Log(v);
                        double b = vals[1];
                        if (b <= 0 || b == 1) throw new FormulaException("#NUM!");
                        return Math.Log(v, b);
                    }
                    case "POWER": {
                        Need(vals, fn, 2, 2);
                        return Math.Pow(vals[0], vals[1]);
                    }
                    case "MOD": {
                        Need(vals, fn, 2, 2);
                        if (vals[1] == 0) throw new FormulaException("#DIV/0!");
                        return vals[0] - vals[1] * Math.Floor(vals[0] / vals[1]);
                    }
                    case "ROUND": return Round(vals, fn, MidpointRounding.AwayFromZero);
                    case "ROUNDUP": return RoundAway(vals, fn, true);
                    case "ROUNDDOWN": return RoundAway(vals, fn, false);
                    case "FLOOR": {
                        Need(vals, fn, 1, 2);
                        double s = vals.Count == 2 ? vals[1] : 1;
                        if (s == 0) return 0;
                        return Math.Floor(vals[0] / s) * s;
                    }
                    case "CEILING": {
                        Need(vals, fn, 1, 2);
                        double s = vals.Count == 2 ? vals[1] : 1;
                        if (s == 0) return 0;
                        return Math.Ceiling(vals[0] / s) * s;
                    }
                }
                throw new FormulaException("#NAME?");
            }

            private static double One(List<double> vals, string fn)
            {
                Need(vals, fn, 1, 1);
                return vals[0];
            }

            private static void Need(List<double> vals, string fn, int min, int max)
            {
                if (vals.Count < min || vals.Count > max) throw new FormulaException("#VALUE!");
            }

            private static double Round(List<double> vals, string fn, MidpointRounding mode)
            {
                Need(vals, fn, 1, 2);
                int digits = 0;
                if (vals.Count == 2) {
                    double d = vals[1];
                    if (d != Math.Floor(d)) throw new FormulaException("#NUM!");
                    if (d < -15 || d > 15) throw new FormulaException("#NUM!");
                    digits = (int)d;
                }
                double factor = Math.Pow(10, digits);
                return Math.Round(vals[0] * factor, mode) / factor;
            }

            private static double RoundAway(List<double> vals, string fn, bool up)
            {
                Need(vals, fn, 1, 2);
                int digits = 0;
                if (vals.Count == 2) {
                    double d = vals[1];
                    if (d != Math.Floor(d)) throw new FormulaException("#NUM!");
                    if (d < -15 || d > 15) throw new FormulaException("#NUM!");
                    digits = (int)d;
                }
                double factor = Math.Pow(10, digits);
                double x = vals[0] * factor;
                double r = up ? Math.Ceiling(Math.Abs(x)) : Math.Floor(Math.Abs(x));
                if (x < 0) r = -r;
                return r / factor;
            }
        }

        private sealed class Parser
        {
            private readonly Scanner scanner;
            private Token current;

            internal Parser(string text)
            {
                scanner = new Scanner(text);
                current = scanner.Next();
            }

            private void Advance() { current = scanner.Next(); }

            private bool Accept(TokKind kind)
            {
                if (current.Kind == kind) { Advance(); return true; }
                return false;
            }

            private void Expect(TokKind kind)
            {
                if (!Accept(kind)) throw new FormulaException("#SYNTAX");
            }

            internal Node Parse()
            {
                Node node = ParseComparison();
                if (current.Kind != TokKind.End) throw new FormulaException("#SYNTAX");
                return node;
            }

            private Node ParseComparison()
            {
                Node left = ParseAdditive();
                while (current.Kind == TokKind.Eq || current.Kind == TokKind.Ne ||
                       current.Kind == TokKind.Lt || current.Kind == TokKind.Gt ||
                       current.Kind == TokKind.Le || current.Kind == TokKind.Ge) {
                    TokKind op = current.Kind;
                    Advance();
                    Node right = ParseAdditive();
                    left = new BinaryNode(op, left, right);
                }
                return left;
            }

            private Node ParseAdditive()
            {
                Node left = ParseMultiplicative();
                while (current.Kind == TokKind.Plus || current.Kind == TokKind.Minus) {
                    TokKind op = current.Kind;
                    Advance();
                    Node right = ParseMultiplicative();
                    left = new BinaryNode(op, left, right);
                }
                return left;
            }

            private Node ParseMultiplicative()
            {
                Node left = ParseUnary();
                while (current.Kind == TokKind.Star || current.Kind == TokKind.Slash) {
                    TokKind op = current.Kind;
                    Advance();
                    Node right = ParseUnary();
                    left = new BinaryNode(op, left, right);
                }
                return left;
            }

            private Node ParseUnary()
            {
                if (Accept(TokKind.Plus)) return ParseUnary();
                if (Accept(TokKind.Minus)) return new UnaryNode(true, ParseUnary());
                return ParsePower();
            }

            private Node ParsePower()
            {
                Node left = ParsePostfix();
                if (Accept(TokKind.Caret)) {
                    Node right = ParseUnary();
                    return new BinaryNode(TokKind.Caret, left, right);
                }
                return left;
            }

            private Node ParsePostfix()
            {
                Node node = ParsePrimary();
                while (true) {
                    if (Accept(TokKind.Percent)) {
                        node = new PercentNode(node);
                        continue;
                    }
                    if (current.Kind == TokKind.Identifier) {
                        string fromName = current.Text;
                        Advance();
                        if (current.Kind != TokKind.ConvertOp) throw new FormulaException("#SYNTAX");
                        while (current.Kind == TokKind.ConvertOp) {
                            Advance();
                            if (current.Kind != TokKind.Identifier) throw new FormulaException("#SYNTAX");
                            string toName = current.Text;
                            Advance();
                            node = new ConversionNode(node, fromName, toName);
                            fromName = toName;
                        }
                        continue;
                    }
                    break;
                }
                return node;
            }

            private Node ParsePrimary()
            {
                if (current.Kind == TokKind.Error) {
                    string code = current.Text;
                    Advance();
                    return new ErrorNode(code);
                }
                if (current.Kind == TokKind.Number) {
                    double v = current.Number;
                    Advance();
                    return new NumberNode(v);
                }
                if (current.Kind == TokKind.Identifier) {
                    string name = current.Text;
                    Advance();
                    if (current.Kind == TokKind.LParen) {
                        Advance();
                        var args = new List<Node>();
                        if (current.Kind != TokKind.RParen) {
                            args.Add(ParseComparison());
                            while (Accept(TokKind.Comma)) args.Add(ParseComparison());
                        }
                        Expect(TokKind.RParen);
                        return new FunctionNode(name, args);
                    }
                    return new VariableNode(name);
                }
                if (Accept(TokKind.LParen)) {
                    Node node = ParseComparison();
                    Expect(TokKind.RParen);
                    return node;
                }
                throw new FormulaException("#SYNTAX");
            }
        }
    }
}
