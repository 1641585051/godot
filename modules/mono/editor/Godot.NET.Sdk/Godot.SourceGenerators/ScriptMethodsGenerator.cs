using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Drawing;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;


namespace Godot.SourceGenerators
{
    [Generator]
    public class ScriptMethodsGenerator : ISourceGenerator
    {
        public void Initialize(GeneratorInitializationContext context)
        {
        }

        public void Execute(GeneratorExecutionContext context)
        {
            if (context.IsGodotSourceGeneratorDisabled("ScriptMethods"))
                return;
#if USE_TRACY
            var allClassesData = context
                .Compilation.SyntaxTrees
                .SelectMany(tree =>
                    tree.GetRoot().DescendantNodes()
                        .OfType<ClassDeclarationSyntax>()
                        .SelectCSharpScriptClasses(context.Compilation)
                        .Where(x => true)
                        .Select(x => new Tuple<INamedTypeSymbol,SyntaxTree>(x.symbol,tree))
                ).ToLookup(t => t.Item1, t => t.Item2)
                .ToDictionary(t => t.Key, t => t.First());

                var allClasses = allClassesData.Keys
                .Distinct<INamedTypeSymbol>( SymbolEqualityComparer.Default)
                .ToArray();

                var allTrees = allClassesData.Values.ToArray();
#endif
            INamedTypeSymbol[] godotClasses = context
                .Compilation.SyntaxTrees
                .SelectMany(tree =>
                    tree.GetRoot().DescendantNodes()
                        .OfType<ClassDeclarationSyntax>()
                        .SelectGodotScriptClasses(context.Compilation)
                        // Report and skip non-partial classes
                        .Where(x =>
                        {
                            if (x.cds.IsPartial())
                            {
                                if (x.cds.IsNested() && !x.cds.AreAllOuterTypesPartial(out _))
                                {
                                    return false;
                                }

                                return true;
                            }
                            return false;
                        })
                        .Select(x => x.symbol)
                )
                .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
                .ToArray();

            var typeCache = new MarshalUtils.TypeCache(context.Compilation);
#if USE_TRACY

            if (allClasses.Length > 0)
            {

                foreach (var iNamedTypeSymbol in allClasses)
                {
                    VisitCSharpClass(
                            context,
                            allClassesData[iNamedTypeSymbol],
                            iNamedTypeSymbol,
                            allClasses,
                            allTrees
                            );
                }
            }
#endif

            if (godotClasses.Length > 0)
            {

                foreach (var godotClass in godotClasses)
                {
                    VisitGodotScriptClass(context, typeCache, godotClass);
                }
            }
        }

        private class MethodOverloadEqualityComparer : IEqualityComparer<GodotMethodData>
        {
            public bool Equals(GodotMethodData x, GodotMethodData y)
                => x.ParamTypes.Length == y.ParamTypes.Length && x.Method.Name == y.Method.Name;

            public int GetHashCode(GodotMethodData obj)
            {
                unchecked
                {
                    return (obj.ParamTypes.Length.GetHashCode() * 397) ^ obj.Method.Name.GetHashCode();
                }
            }
        }

#if USE_TRACY
        private class UsingFind : CSharpSyntaxWalker
        {

            public List<UsingDirectiveSyntax> AllUsingDirectiveSyntaxes { get; private set; } =
                new List<UsingDirectiveSyntax>();

            public override void VisitUsingDirective(UsingDirectiveSyntax node)
            {

                AllUsingDirectiveSyntaxes.Add(node);

                base.VisitUsingDirective(node);
            }

        }

        private class MethodCallSymbolFound : CSharpSyntaxWalker
        {

            public List<InvocationExpressionSyntax> MethodCalls { get; private set; } = new List<InvocationExpressionSyntax>();

            public override void VisitInvocationExpression(InvocationExpressionSyntax node)
            {
                MethodCalls.Add(node);

                base.VisitInvocationExpression(node);


            }

        }




        private static void VisitCSharpClass(GeneratorExecutionContext context,
            SyntaxTree tree,
            INamedTypeSymbol symbol,
            INamedTypeSymbol[] allClass,
            SyntaxTree[] allTrees)
        {

            // Classes with private access aren't analyzed uniformly, because if users want to analyze these symbols,
            // they need to temporarily make them public themselves. This aligns with C#'s design intention.
            if (symbol.DeclaredAccessibility == Accessibility.Private)
            {
                return;
            }

            // Specifically, class type symbols that skip all Tool attribute annotations
            if (symbol.GetAttributes().Any(a => a.AttributeClass?.Name == "ToolAttribute" & a.AttributeClass?.ContainingNamespace.FullQualifiedNameOmitGlobal() == "Godot" ))
            {
                return;
            }

            // As long as there's one type that's private in the whole type structure, the downstream types won't be analyzed.
            // ToolAttribute Also works
            var fullNameElements = symbol.ToDisplayString().Split('.').ToList();

            for (var i = 1; i < fullNameElements.Count; i++)
            {
                var needBuildElements = new List<string>();
                for (var j = 0; j < fullNameElements.Count -i; j++)
                {
                    needBuildElements.Add(fullNameElements[j]);
                }

                if (allClass.Any(e => (e.ToDisplayString() == string.Join(".", needBuildElements) && e.DeclaredAccessibility == Accessibility.Private) | e.GetAttributes().Any(a => a.AttributeClass?.Name == "ToolAttribute" & a.AttributeClass?.ContainingNamespace.FullQualifiedNameOmitGlobal() == "Godot" )))
                {
                    return;
                }

            }


            var findAllUsing = new UsingFind();

            INamespaceSymbol namespaceSymbol = symbol.ContainingNamespace;
            string classNs = namespaceSymbol != null && !namespaceSymbol.IsGlobalNamespace ?
                namespaceSymbol.FullQualifiedNameOmitGlobal() :
                string.Empty;
            bool hasNamespace = classNs.Length != 0;

            if (classNs.Contains("Godot.") | classNs == "Godot" |
            classNs.Contains("GodotTools.") | classNs == "GodotTools")
            {
                return;
            }

            findAllUsing.Visit(tree.GetRoot());

            string uniqueHint = symbol.FullQualifiedNameOmitGlobal().SanitizeQualifiedNameForUniqueHint() + "_ProFileMethod.generated";

            var source = new StringBuilder();

            var usings = BasicUsing(source).ToList();

            foreach (var usingDirectiveSyntax in findAllUsing.AllUsingDirectiveSyntaxes)
            {

                var fullString = usingDirectiveSyntax.ToFullString();
                if (fullString == "") continue;
                if (usings.Any(e => e.StartsWith(fullString.Replace("\r","").Replace("\n","")))) continue;
                source.Append(fullString);
                usings.Add(fullString);

            }

            source.Append("\n");

            if (hasNamespace)
            {
                source.Append("namespace ");
                source.Append(classNs);
                source.Append(" {\n\n");
            }

            var classNa = symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

            var classNaFull = symbol.ToDisplayString();

            var members = symbol.GetMembers();

            var methodSymbols = members
                .Where(s => s.Kind == SymbolKind.Method && !s.IsImplicitlyDeclared)
                .Cast<IMethodSymbol>()
                .Where(m => m.MethodKind == MethodKind.Ordinary);


            source.Append("        public class ");
            source.Append("ProFilePatchClass");
            source.Append(classNa);
            //class
            source.Append("\n        {\n");

            var attributesDefineFunc = new List<KeyValuePair<string, Tuple<Action<StringBuilder, object[]>, object[]>>>();

            var allParchClassMethodNonThisProject = new List<string>();

            var hasBuildGenerateFuncName = new List<string>();

            foreach (var methodSymbol in methodSymbols)
            {
                // Extern methods won’t be recorded because these methods are defined externally and unrelated to the current project.
                // Plus, Extern methods are protected, and there’s no way to actively bypass that protection.
                if (methodSymbol.IsExtern)
                {
                    return;
                }

                var methodName = methodSymbol.Name;

                var generateAttributeCount = 0;

                string generateName = methodName;

                string[] generateParam = {};

                string[] allParamType = {};

                var methodArgs = methodSymbol.Parameters.Length != 0 ? String.Join(",", methodSymbol.Parameters.Select(t => "typeof(" + t.Type.ToDisplayString() + ")")) : null;

                foreach (var attributeData in methodSymbol.GetAttributes())
                {


                    var attributeType = attributeData.AttributeClass;

                    var fullNameSpace = attributeType?.ContainingNamespace.FullQualifiedNameOmitGlobal();

                    // Only properties within the Godot.ProFiling namespace will be analyzed
                    if (fullNameSpace != "Godot.ProFiling")
                    {
                        continue;
                    }

                    var args = new List<object>();
                    foreach (var attributeDataConstructorArgument in attributeData.ConstructorArguments)
                    {
                        if (attributeDataConstructorArgument.Kind == TypedConstantKind.Array)
                        {
                            if (attributeDataConstructorArgument.Values != null)
                                args.Add(attributeDataConstructorArgument.Values);

                        }
                        else
                        {
                            if (attributeDataConstructorArgument.Value != null)
                                args.Add(attributeDataConstructorArgument.Value);
                        }

                    }

                    if (attributeType is { Name: "GenerateMethodUsingTypesAttribute" })
                    {
                        void GenerateMethodUsingTypes(StringBuilder builder, object[] subArgs)
                        {
                            if (subArgs[0] is not ImmutableArray<TypedConstant> types)
                            {
                                return;
                            }

                            if (subArgs[1] is not ImmutableArray<TypedConstant> types2)
                            {
                                return;
                            }

                            var generateTypes = new List<string>();

                            foreach (var type in types)
                            {
                                if (type.Value is Type)
                                {
                                    generateTypes.Add("typeof(" + type.Type?.ToDisplayString() + ")");
                                }

                            }

                            var result = GenerateMethodBuild(methodSymbol, generateTypes.ToArray(), hasBuildGenerateFuncName, methodName);

                            if (result.Item2)
                            {
                                generateName = result.Item1;

                                generateParam = generateTypes.ToArray();

                                var allTypes = new List<string>();

                                foreach (var type in types2)
                                {
                                    if (type.Value is Type )
                                    {
                                        allTypes.Add("typeof(" + type.Type?.ToDisplayString() + ")");
                                    }

                                }

                                allParamType = allTypes.ToArray();


                            }

                        }

                        if (!attributesDefineFunc.Any(p => p.Key.Contains(attributeType.Name)))
                        {
                            attributesDefineFunc.Add(new KeyValuePair<string, Tuple<Action<StringBuilder, object[]>, object[]>>(attributeType.Name + generateAttributeCount, new Tuple<Action<StringBuilder, object[]>, object[]>(GenerateMethodUsingTypes, args.ToArray())));
                            generateAttributeCount++;
                        }

                    }
                    else if (attributeType is { Name: "OverNameAttribute" })
                    {

                        // see profiling.cpp ProFileEditorPlugin::get_state OverNameAttribute
                        void OverName(StringBuilder builder, object[] subArgs)
                        {
                            if (subArgs[0] is not string overNameArg)
                            {
                                return;
                            }

                            builder.Append("                    var overName =");
                            builder.Append("@\"");
                            builder.Append(overNameArg);
                            builder.Append("\"");
                            builder.Append(";\n");

                            builder.Append("			        using var overNameNativeStr = Marshaling.ConvertStringToNative(overName);\n");

                            builder.Append("			        NativeFuncs.godotsharp_godot_proFile_emit_zero_name(ctx, overNameNativeStr);\n");

                        }

                        if (!attributesDefineFunc.Any(p => p.Key.Contains(attributeType.Name)))
                        {
                            attributesDefineFunc.Add(new KeyValuePair<string, Tuple<Action<StringBuilder, object[]>, object[]>>(attributeType.Name, new Tuple<Action<StringBuilder, object[]>, object[]>(OverName, args.ToArray())));
                        }

                    }
                    else if (attributeType is { Name: "OverColorAttribute" })
                    {
                        // see profiling.cpp ProFileEditorPlugin::get_state OverNameAttribute
                        void OverColor(StringBuilder builder, object[] subArgs)
                        {
                            if (subArgs[0] is not string overColorArg)
                            {
                                return;
                            }

                            if (!overColorArg.StartsWith("Colors."))
                            {
                                return;
                            }

                            builder.Append("			        var colorToInt = ");
                            builder.Append(overColorArg);
                            builder.Append(".ToHtml(false);\n");

                            builder.Append("                    var num = (uint)int.Parse(colorToInt, System.Globalization.NumberStyles.HexNumber);\n");

                            builder.Append("			        NativeFuncs.godotsharp_godot_proFile_emit_zero_color(ctx, num);\n");


                        }

                        if (!attributesDefineFunc.Any(p => p.Key.Contains(attributeType.Name)))
                        {
                            attributesDefineFunc.Add(new KeyValuePair<string, Tuple<Action<StringBuilder, object[]>, object[]>>(attributeType.Name, new Tuple<Action<StringBuilder, object[]>, object[]>(OverColor, args.ToArray())));
                        }


                    }
                    else if (attributeType is { Name: "OverTextAttribute" })
                    {

                        void OverText(StringBuilder builder, object[] subArgs)
                        {

                            if (subArgs[0] is not string overTextArg)
                            {
                                return;
                            }

                            builder.Append("                    var overText =");
                            builder.Append("@\"");
                            builder.Append(overTextArg);
                            builder.Append("\"");
                            builder.Append(";\n");

                            builder.Append("			        using var overTextNativeStr = Marshaling.ConvertStringToNative(overText);\n");

                            builder.Append("			        NativeFuncs.godotsharp_godot_proFile_emit_zero_name(ctx, overTextNativeStr);\n");


                        }

                        if (!attributesDefineFunc.Any(p => p.Key.Contains(attributeType.Name)))
                        {
                            attributesDefineFunc.Add(new KeyValuePair<string, Tuple<Action<StringBuilder, object[]>, object[]>>(attributeType.Name, new Tuple<Action<StringBuilder, object[]>, object[]>(OverText, args.ToArray())));
                        }

                    }
                    else if (attributeType is { Name: "DetailedRecordAttribute" })
                    {

                        void DetailedRecord(StringBuilder builder, object[] subArgs)
                        {

                            if (subArgs[0] is not bool isLimitDetectionBeyondTheMethodsScope)
                            {
                                return;
                            }

                            var methodFound = new MethodCallSymbolFound();

                            var syntaxReference = methodSymbol.DeclaringSyntaxReferences;
                            var syntaxNodes = syntaxReference.Select(syntaxRef => syntaxRef.GetSyntax());

                            var methodDeclaration = syntaxNodes.OfType<MethodDeclarationSyntax>()
                                .First(mds => mds.Identifier.ValueText.Contains(methodSymbol.Name));

                            methodFound.Visit(methodDeclaration.Body);

                            var nowBuildSourceText = builder.ToString();

                            var insert0 = string.Intern("//ProFilePatchMethodClass " + methodName + " DetailedRecord insert" + methodArgs);

                            var insert1 = string.Intern("//ProFilePatchMethodClass " + methodName + " DetailedRecord insert1" + methodArgs);

                            var insert2 = string.Intern("//ProFilePatchMethodClass " + methodName + " DetailedRecord insert2" + methodArgs);

                            if (nowBuildSourceText.Contains(insert0))
                            {

                                builder.Append("                private static Dictionary<string,System.Reflection.MethodInfo[]> cacheTargetMethods = new  Dictionary<string,System.Reflection.MethodInfo[]>();\n");

                                foreach (var invocation in methodFound.MethodCalls)
                                {

                                    var parentNode = invocation.Expression.Parent;
                                    if (parentNode == null)
                                    {
                                        continue;
                                    }

                                    var callType = context.Compilation.GetSemanticModel(tree).GetTypeInfo(parentNode).Type;

                                    if (callType == null) continue;

                                    if (allClass.Any(c =>
                                    {
                                        var classStr = c.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                                        return callType.Name == classStr | callType.Name.EndsWith(classStr);
                                    }))
                                    {
                                        continue;
                                    }

                                    string methodStr = "";

                                    ISymbol? callMethodSymbol = null;

                                    if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
                                    {

                                        methodStr = memberAccess.Name.Identifier.ValueText;

                                        callMethodSymbol = context.Compilation.GetSemanticModel(tree)
                                            .GetSymbolInfo(memberAccess).Symbol;

                                    }
                                    else if (invocation.Expression is IdentifierNameSyntax identifierName)
                                    {
                                        methodStr = identifierName.Identifier.ValueText;

                                        callMethodSymbol = context.Compilation.GetSemanticModel(tree)
                                            .GetSymbolInfo(identifierName).Symbol;
                                    }



                                    if (allParchClassMethodNonThisProject.Any(n => n.Contains(methodStr)))
                                    {
                                        continue;
                                    }


                                    builder.Append("             public class ");
                                    builder.Append("ProFilePatchClass_");
                                    builder.Append(callType.Name);
                                    builder.Append("_");
                                    builder.Append(methodStr);
                                    //class
                                    builder.Append("\n               {\n");


                                    //method0
                                    builder.Append("                     static void ");
                                    builder.Append("Prefix(out IntPtr __state)");
                                    builder.Append("\n                   {\n");

                                    TemplateGeneratorProFix(callMethodSymbol, builder, false);

                                    builder.Append("\n                   }\n");

                                    //method2
                                    builder.Append("                     static void ");
                                    builder.Append("Postfix(IntPtr __state)");
                                    builder.Append("\n                   {\n");

                                    TemplateGeneratorPostFix(builder);

                                    builder.Append("\n                   }\n");

                                    //class
                                    builder.Append("\n               }\n\n");

                                    // add full name on allParchClassMethodNonThisProject
                                    var fullName = string.Intern(string.Join("_", "ProFilePatchClass", callType.Name, methodStr));

                                    // classNs may be is String.Empty
                                    allParchClassMethodNonThisProject.Add(fullName);

                                }


                            }
                            else if (nowBuildSourceText.Contains(insert1))
                            {

                                foreach (var invocation in methodFound.MethodCalls)
                                {
                                    var parentNode = invocation.Expression.Parent;

                                    if (parentNode == null)
                                    {
                                        continue;
                                    }

                                    var callType = context.Compilation.GetSemanticModel(tree).GetTypeInfo(parentNode).Type;

                                    if (callType == null) continue;

                                    if (allClass.Any(c =>
                                    {
                                        var classStr = c.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                                        return callType.Name == classStr | callType.Name.EndsWith(classStr);
                                    }))
                                    {
                                        continue;
                                    }

                                    string methodStr = "";

                                    if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
                                    {
                                        methodStr = memberAccess.Name.Identifier.ValueText;

                                    }
                                    else if (invocation.Expression is IdentifierNameSyntax identifierName)
                                    {
                                        methodStr = identifierName.Identifier.ValueText;

                                    }

                                    var targetSearchName = string.Intern(string.Join("_", "ProFilePatchClass", callType.Name, methodStr));

                                    var targetClassFullName = allParchClassMethodNonThisProject.First(n => n == targetSearchName);

                                    builder.Append("                    //add Patch on: ");
                                    builder.Append(targetSearchName);
                                    builder.Append("\n");

                                    builder.Append("                    if(!cacheTargetMethods.ContainsKey(\"");
                                    builder.Append(methodStr);
                                    builder.Append("\")\n                       {");

                                    builder.Append("                    var original");
                                    builder.Append(targetSearchName);
                                    builder.Append(" = typeof(");
                                    builder.Append(callType.Name);
                                    builder.Append(").GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance)");
                                    builder.Append(".Where(m => m.Name == ");
                                    builder.Append(methodStr);
                                    builder.Append(");\n");

                                    builder.Append("                    cacheTargetMethods.Add(\"");
                                    builder.Append(methodStr);
                                    builder.Append("\",original.ToArray()");
                                    builder.Append(targetSearchName);
                                    builder.Append(");");

                                    builder.Append("                        }\n");

                                    builder.Append("                    var prefix");
                                    builder.Append(" = typeof(");
                                    builder.Append(targetClassFullName);
                                    builder.Append(").GetMethod(\"Prefix\");\n");


                                    builder.Append("                    var postfix");
                                    builder.Append(" = typeof(");
                                    builder.Append(targetClassFullName);
                                    builder.Append(").GetMethod(\"Postfix\");\n");


                                    builder.Append("                    foreach(var methods in cacheTargetMethods[\"");
                                    builder.Append(methodStr);
                                    builder.Append("\"])\n");
                                    builder.Append("                    {\n");
                                    builder.Append("                        var prefixF = new HarmonyMethod(prefix);\n");
                                    builder.Append("                        var postfixF = new HarmonyMethod(postfix);\n");
                                    builder.Append("                        foreach(var method in methods)\n");
                                    builder.Append("                        {\n");

                                    builder.Append("                            CSProFilingMain.hook.Patch(method, prefixF, postfixF);\n");
                                    builder.Append("                        }\n");
                                    builder.Append("                    }\n");


                                }


                            }
                            else if (nowBuildSourceText.Contains(insert2))
                            {
                                if (!isLimitDetectionBeyondTheMethodsScope)
                                {
                                    return;
                                }

                                foreach (var invocation in methodFound.MethodCalls)
                                {
                                    var parentNode = invocation.Expression.Parent;

                                    if (parentNode == null)
                                    {
                                        continue;
                                    }

                                    var callType = context.Compilation.GetSemanticModel(tree).GetTypeInfo(parentNode).Type;

                                    if (callType == null) continue;

                                    if (allClass.Any(c =>
                                        {
                                            var classStr =
                                                c.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                                            return callType.Name == classStr | callType.Name.EndsWith(classStr);
                                        }))
                                    {
                                        continue;
                                    }

                                    string methodStr = "";

                                    if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
                                    {
                                        methodStr = memberAccess.Name.Identifier.ValueText;

                                    }
                                    else if (invocation.Expression is IdentifierNameSyntax identifierName)
                                    {
                                        methodStr = identifierName.Identifier.ValueText;

                                    }

                                    builder.Append("                    //UnPatch : ");
                                    builder.Append(callType.Name);
                                    builder.Append(".");
                                    builder.Append(methodStr);
                                    builder.Append("\n");

                                    builder.Append("                    foreach(var methods in cacheTargetMethods[\"");
                                    builder.Append(methodStr);
                                    builder.Append("\"])\n");
                                    builder.Append("                    {\n");
                                    builder.Append("                        foreach(var method in methods)\n");
                                    builder.Append("                        {\n");
                                    builder.Append("                            CSProFilingMain.hook.Unpatch(method, HarmonyPatchType.Prefix);\n");
                                    builder.Append("                            CSProFilingMain.hook.Unpatch(method, HarmonyPatchType.Postfix);\n");
                                    builder.Append("                        }\n");

                                    builder.Append("                    }\n");



                                }


                            }

                        }

                        if (!attributesDefineFunc.Any(p => p.Key.Contains(attributeType.Name)))
                        {
                            attributesDefineFunc.Add(new KeyValuePair<string, Tuple<Action<StringBuilder, object[]>, object[]>>(attributeType.Name, new Tuple<Action<StringBuilder, object[]>, object[]>(DetailedRecord, args.ToArray())));
                        }

                    }

                }

                var generateMethodUsingTypesAttributeTuple = new Stack<KeyValuePair<string,Tuple<Action<StringBuilder,object[]>,object[]>>>(attributesDefineFunc.Where(pair => pair.Key.StartsWith("GenerateMethodUsingTypesAttribute")));

                Next:
                if (methodSymbol.IsGenericMethod)
                {
                    if (generateMethodUsingTypesAttributeTuple.Count == 0)
                    {
                        goto End;
                    }

                    var generateFunc = generateMethodUsingTypesAttributeTuple.Pop();
                    generateFunc.Value.Item1(source, generateFunc.Value.Item2);

                }

                if (!methodSymbol.IsGenericMethod)
                {
                    source.Append("        [HarmonyPatch(typeof(");
                    source.Append(classNaFull);
                    source.Append(")");
                    source.Append(")]\n");
                    source.Append("        class ");
                    source.Append("ProFilePatchMethodClass");
                    source.Append(BaseMethodNameBuild(methodSymbol, methodName));
                }
                else
                {
                    source.Append("        [HarmonyPatch]\n");
                    source.Append("        class ");
                    source.Append("ProFilePatchMethodClass");
                    source.Append(generateName);
                }

                //sub class
                source.Append("\n        {\n");



                //detailedRecord insert pos
                var detailedRecordAttributeTuple = attributesDefineFunc.FirstOrDefault(pair => pair.Key == "DetailedRecordAttribute").Value;
                if (detailedRecordAttributeTuple != null)
                {
                    source.Append("//ProFilePatchMethodClass " + methodName + " DetailedRecord insert" + methodArgs + "\n");

                    detailedRecordAttributeTuple.Item1(source, detailedRecordAttributeTuple.Item2);

                }

                if (methodSymbol.IsGenericMethod)
                {
                    //https://github.com/pardeike/Harmony/issues/121
                    source.Append("           static System.Reflection.MethodBase TargetMethod()\n");
                    source.Append("           {");
                    source.Append("                 return typeof(");
                    source.Append(classNaFull);
                    source.Append(").GetMethods().Where(m => m.Name ==");
                    source.Append(methodName);
                    source.Append(" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == ");
                    source.Append(generateParam.Length);
                    source.Append(" && m.GetParameters().Select(p => p.ParameterType.IsGenericParameter? typeof(GenerateMethodUsingTypesAttribute) : p.ParameterType).Concat(new [] { m.ReturnType }).ToArray().SequenceEqual(");
                    source.Append("new Type[]{" + string.Join(",",allParamType) + "}");
                    source.Append(").First().MakeGenericMethod(");
                    source.Append("new Type[]{" + string.Join(",",generateParam) + "}");
                    source.Append(");\n");
                    source.Append("           }");

                }

                source.Append("        // Patch");
                source.Append(methodName);
                source.Append("//\n");

                //HarmonyPrefix//

                if (!methodSymbol.IsGenericMethod)
                {
                    source.Append("           [HarmonyPatch(\"");
                    source.Append(methodName);
                    source.Append("\"");

                    if (methodArgs != null)
                    {
                        source.Append(",");
                        source.Append(methodArgs);

                    }
                    source.Append(")]\n");
                }

                source.Append("           [HarmonyPrefix]\n");
                source.Append("           static void ");
                source.Append(methodName);
                source.Append("Prefix(");
                source.Append("out IntPtr __state)");

                //method
                source.Append("\n         {\n");

                //detailedRecord insert pos

                var detailedRecordAttributeTuplePrefix = attributesDefineFunc.FirstOrDefault(pair => pair.Key == "DetailedRecordAttribute").Value;
                if (detailedRecordAttributeTuplePrefix != null)
                {

                    source.Append("//ProFilePatchMethodClass " + methodName + " DetailedRecord insert1" + methodArgs + "\n");

                    detailedRecordAttributeTuplePrefix.Item1(source, detailedRecordAttributeTuplePrefix.Item2);

                }

                TemplateGeneratorProFix(methodSymbol, source);

                //OverName insert pos
                var overNameTuple = attributesDefineFunc.FirstOrDefault(pair => pair.Key == "OverNameAttribute").Value;
                overNameTuple?.Item1(source, overNameTuple.Item2);

                //OverColor insert pos
                var overColorTuple = attributesDefineFunc.FirstOrDefault(pair => pair.Key == "OverColorAttribute").Value;
                overColorTuple?.Item1(source, overColorTuple.Item2);

                //OverText insert pos
                var overTextTuple = attributesDefineFunc.FirstOrDefault(pair => pair.Key == "OverTextAttribute").Value;
                overTextTuple?.Item1(source, overTextTuple.Item2);

                //method
                source.Append("\n         }\n");

                //HarmonyPostfix//

                if (!methodSymbol.IsGenericMethod)
                {
                    source.Append("         [HarmonyPatch(\"");
                    source.Append(methodName);
                    source.Append("\"");
                    if (methodArgs != null)
                    {
                        source.Append(",");
                        source.Append(methodArgs);

                    }
                    source.Append(")]\n");
                }

                source.Append("           [HarmonyPostfix]\n");
                source.Append("           static void ");
                source.Append(methodName);
                source.Append("Postfix(");
                source.Append("IntPtr __state)");

                //method
                source.Append("\n         {\n");

                TemplateGeneratorPostFix(source);

                //detailedRecord insert pos
                var detailedRecordAttributeTuplePostfix = attributesDefineFunc.FirstOrDefault(pair => pair.Key == "DetailedRecordAttribute").Value;
                if (detailedRecordAttributeTuplePostfix != null)
                {
                    source.Append("//ProFilePatchMethodClass " + methodName + " DetailedRecord insert2" + methodArgs + "\n");

                    detailedRecordAttributeTuplePostfix?.Item1(source, detailedRecordAttributeTuplePostfix.Item2);

                }

                //method
                source.Append("\n         }\n");

                //sub class
                source.Append("\n        }\n");

                if (methodSymbol.IsGenericMethod)
                {
                    goto Next;
                }

                End:
                attributesDefineFunc.Clear();

            }

            //class
            source.Append("\n        }\n");

            if (hasNamespace)
            {
                source.Append("\n}\n");
            }


            context.AddSource(uniqueHint, SourceText.From(source.ToString(), Encoding.UTF8));
            return;

            string[] BasicUsing(StringBuilder Source)
            {
                var result = new[]
                {
                    "using Godot;\n",
                    "using Godot.ProFiling;\n",
                    "using Godot.NativeInterop;\n",
                    "using System;\n",
                    "using System.Linq;\n",
                    "using System.Collections.Generic;\n",
                    "using HarmonyLib;\n",
                    "using ProFiling;\n"

                };

                foreach (var use in result)
                {
                    Source.Append(use);
                }

                return result;
            }

            void TemplateGeneratorProFix(ISymbol methodSymbol, StringBuilder source, bool isShowDefineLine = true)
            {

                var definedLocation = methodSymbol.Locations.First();
                var defineLine = GetMethodDefineLine(methodSymbol);
                var definePath = definedLocation.Path();

                var formatStr = string.Intern(string.Join("#", definePath, methodSymbol.Name, defineLine));

                source.Append("                 var filePath = ");
                source.Append("@\"");
                source.Append(definePath);
                source.Append("\"");
                source.Append(";\n");

                if (isShowDefineLine)
                {
                    source.Append("                 var methodLine = ");
                    source.Append(defineLine.ToString());
                    source.Append(";\n");
                }

                source.Append("                 var memberName = ");
                source.Append("\"");
                source.Append(methodSymbol.Name);
                source.Append("\"");
                source.Append(";\n");

                source.Append("                 var locationFormatStr = ");
                source.Append("@\"");
                source.Append(formatStr);
                source.Append("\"");
                source.Append(";\n");


                source.Append("			        using var memberNameNativeStr = Marshaling.ConvertStringToNative(memberName);\n");

                source.Append("			        using var fileNameNativeStr = Marshaling.ConvertStringToNative(filePath.Replace(\".cs\",\"\").Split(filePath.Contains(System.IO.Path.DirectorySeparatorChar) ? System.IO.Path.DirectorySeparatorChar : System.IO.Path.AltDirectorySeparatorChar)[^1]);\n");

                source.Append("			        using var filePathNativeStr = Marshaling.ConvertStringToNative(filePath);\n");

                source.Append("			        using var locationFormatNativeStr = Marshaling.ConvertStringToNative(locationFormatStr);\n");

                source.Append("			        var ctx = NativeFuncs.godotsharp_godot_profile_zone_script_begin(locationFormatNativeStr, filePathNativeStr, memberNameNativeStr, fileNameNativeStr,");

                source.Append(isShowDefineLine ? "(uint)methodLine" : "0");

                source.Append(");\n");

                source.Append("                 __state = ctx;\n");


            }

            Tuple<string,bool> GenerateMethodBuild(IMethodSymbol methodSymbol,string[] generateTypes, List<string> hasBuildFuncName, String methodName)
            {

                var typesListName = Md5Build(generateTypes.ToList());

                if (hasBuildFuncName.Any(e => e == typesListName))
                {
                    // If the same method has already been generated, return false
                    return new Tuple<string, bool>("",false);
                }

                var definePos = GetMethodDefineLine(methodSymbol);

                var newMethodName = methodName + typesListName + definePos;

                hasBuildFuncName.Add(typesListName);

                return new Tuple<string, bool>(newMethodName, methodSymbol.IsGenericMethod);

            }

            void TemplateGeneratorPostFix(StringBuilder source)
            {

                source.Append("                 NativeFuncs.godotsharp_godot_profile_zone_script_end(__state);\n");

            }

            string BaseMethodNameBuild(IMethodSymbol methodSymbol, string methodName)
            {
                var typeNames = methodSymbol.Parameters.Select(type => "typeof(" + type.Type.ToDisplayString() + ")").Concat(new[]{ "typeof(" + methodSymbol.ReturnType.ToDisplayString() + ")" }).ToList();

                return methodName + Md5Build(typeNames) + GetMethodDefineLine(methodSymbol);
            }

            int GetMethodDefineLine(ISymbol methodSymbol)
            {
                var definedLocation = methodSymbol.Locations.First();
                return definedLocation.StartLine() + 1;
            }

            string Md5Build(List<string> elements)
            {
                string result;
                using (var md5 = new MD5CryptoServiceProvider())
                {
                    var data = Encoding.UTF8.GetBytes(string.Join("", elements));
                    var hashBytes = md5.ComputeHash(data);

                    var sb = new StringBuilder();
                    foreach (var b in hashBytes)
                        sb.Append(b.ToString("x2")); // hex format

                    result = sb.ToString();
                }

                return result;
            }


        }

#endif

        private static void VisitGodotScriptClass(
            GeneratorExecutionContext context,
            MarshalUtils.TypeCache typeCache,
            INamedTypeSymbol symbol
        )
        {
            INamespaceSymbol namespaceSymbol = symbol.ContainingNamespace;
            string classNs = namespaceSymbol != null && !namespaceSymbol.IsGlobalNamespace ?
                namespaceSymbol.FullQualifiedNameOmitGlobal() :
                string.Empty;
            bool hasNamespace = classNs.Length != 0;

            bool isInnerClass = symbol.ContainingType != null;

            string uniqueHint = symbol.FullQualifiedNameOmitGlobal().SanitizeQualifiedNameForUniqueHint()
                                + "_ScriptMethods.generated";

            var source = new StringBuilder();

            source.Append("using Godot;\n");
            source.Append("using Godot.NativeInterop;\n");
            source.Append("\n");

            if (hasNamespace)
            {
                source.Append("namespace ");
                source.Append(classNs);
                source.Append(" {\n\n");
            }


            if (isInnerClass)
            {
                var containingType = symbol.ContainingType;
                AppendPartialContainingTypeDeclarations(containingType);

                void AppendPartialContainingTypeDeclarations(INamedTypeSymbol? containingType)
                {
                    if (containingType == null)
                        return;

                    AppendPartialContainingTypeDeclarations(containingType.ContainingType);

                    source.Append("partial ");
                    source.Append(containingType.GetDeclarationKeyword());
                    source.Append(" ");
                    source.Append(containingType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
                    source.Append("\n{\n");
                }
            }

            var classNa = symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

            source.Append("partial class ");
            source.Append(classNa);
            source.Append("\n{\n");

            var members = symbol.GetMembers();

            var methodSymbols = members
                .Where(s => s.Kind == SymbolKind.Method && !s.IsImplicitlyDeclared)
                .Cast<IMethodSymbol>()
                .Where(m => m.MethodKind == MethodKind.Ordinary);

            var godotClassMethods = methodSymbols.WhereHasGodotCompatibleSignature(typeCache)
                .Distinct(new MethodOverloadEqualityComparer())
                .ToArray();

            source.Append("#pragma warning disable CS0109 // Disable warning about redundant 'new' keyword\n");

            source.Append("    /// <summary>\n")
                .Append("    /// Cached StringNames for the methods contained in this class, for fast lookup.\n")
                .Append("    /// </summary>\n");

            source.Append(
                $"    public new class MethodName : {symbol.BaseType!.FullQualifiedNameIncludeGlobal()}.MethodName {{\n");

            // Generate cached StringNames for methods and properties, for fast lookup

            var distinctMethodNames = godotClassMethods
                .Select(m => m.Method.Name)
                .Distinct()
                .ToArray();

            foreach (string methodName in distinctMethodNames)
            {
                source.Append("        /// <summary>\n")
                    .Append("        /// Cached name for the '")
                    .Append(methodName)
                    .Append("' method.\n")
                    .Append("        /// </summary>\n");

                source.Append("        public new static readonly global::Godot.StringName @");
                source.Append(methodName);
                source.Append(" = \"");
                source.Append(methodName);
                source.Append("\";\n");
            }

            source.Append("    }\n"); // class GodotInternal

            // Generate GetGodotMethodList

            if (godotClassMethods.Length > 0)
            {
                const string ListType = "global::System.Collections.Generic.List<global::Godot.Bridge.MethodInfo>";

                source.Append("    /// <summary>\n")
                    .Append("    /// Get the method information for all the methods declared in this class.\n")
                    .Append("    /// This method is used by Godot to register the available methods in the editor.\n")
                    .Append("    /// Do not call this method.\n")
                    .Append("    /// </summary>\n");

                source.Append("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]\n");

                source.Append("    internal new static ")
                    .Append(ListType)
                    .Append(" GetGodotMethodList()\n    {\n");

                source.Append("        var methods = new ")
                    .Append(ListType)
                    .Append("(")
                    .Append(godotClassMethods.Length)
                    .Append(");\n");

                foreach (var method in godotClassMethods)
                {
                    var methodInfo = DetermineMethodInfo(method);
                    AppendMethodInfo(source, methodInfo);
                }

                source.Append("        return methods;\n");
                source.Append("    }\n");
            }

            source.Append("#pragma warning restore CS0109\n");

            // Generate InvokeGodotClassMethod

            if (godotClassMethods.Length > 0)
            {
                source.Append("    /// <inheritdoc/>\n");
                source.Append("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]\n");
                source.Append("    protected override bool InvokeGodotClassMethod(in godot_string_name method, ");
                source.Append("NativeVariantPtrArgs args, out godot_variant ret)\n    {\n");

                foreach (var method in godotClassMethods)
                {
                    GenerateMethodInvoker(method, source);
                }

                source.Append("        return base.InvokeGodotClassMethod(method, args, out ret);\n");

                source.Append("    }\n");
            }

            // Generate InvokeGodotClassStaticMethod

            var godotClassStaticMethods = godotClassMethods.Where(m => m.Method.IsStatic).ToArray();

            if (godotClassStaticMethods.Length > 0)
            {
                source.Append("#pragma warning disable CS0109 // Disable warning about redundant 'new' keyword\n");
                source.Append("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]\n");
                source.Append("    internal new static bool InvokeGodotClassStaticMethod(in godot_string_name method, ");
                source.Append("NativeVariantPtrArgs args, out godot_variant ret)\n    {\n");

                foreach (var method in godotClassStaticMethods)
                {
                    GenerateMethodInvoker(method, source);
                }

                source.Append("        ret = default;\n");
                source.Append("        return false;\n");
                source.Append("    }\n");

                source.Append("#pragma warning restore CS0109\n");
            }

            // Generate HasGodotClassMethod

            if (distinctMethodNames.Length > 0)
            {
                source.Append("    /// <inheritdoc/>\n");
                source.Append("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]\n");
                source.Append("    protected override bool HasGodotClassMethod(in godot_string_name method)\n    {\n");

                foreach (string methodName in distinctMethodNames)
                {
                    GenerateHasMethodEntry(methodName, source);
                }

                source.Append("        return base.HasGodotClassMethod(method);\n");

                source.Append("    }\n");
            }

            source.Append("}\n"); // partial class

            if (isInnerClass)
            {
                var containingType = symbol.ContainingType;

                while (containingType != null)
                {
                    source.Append("}\n"); // outer class

                    containingType = containingType.ContainingType;
                }
            }

            if (hasNamespace)
            {
                source.Append("\n}\n");
            }

            context.AddSource(uniqueHint, SourceText.From(source.ToString(), Encoding.UTF8));
        }

        private static void AppendMethodInfo(StringBuilder source, MethodInfo methodInfo)
        {
            source.Append("        methods.Add(new(name: MethodName.@")
                .Append(methodInfo.Name)
                .Append(", returnVal: ");

            AppendPropertyInfo(source, methodInfo.ReturnVal);

            source.Append(", flags: (global::Godot.MethodFlags)")
                .Append((int)methodInfo.Flags)
                .Append(", arguments: ");

            if (methodInfo.Arguments is { Count: > 0 })
            {
                source.Append("new() { ");

                foreach (var param in methodInfo.Arguments)
                {
                    AppendPropertyInfo(source, param);

                    // C# allows colon after the last element
                    source.Append(", ");
                }

                source.Append(" }");
            }
            else
            {
                source.Append("null");
            }

            source.Append(", defaultArguments: null));\n");
        }

        private static void AppendPropertyInfo(StringBuilder source, PropertyInfo propertyInfo)
        {
            source.Append("new(type: (global::Godot.Variant.Type)")
                .Append((int)propertyInfo.Type)
                .Append(", name: \"")
                .Append(propertyInfo.Name)
                .Append("\", hint: (global::Godot.PropertyHint)")
                .Append((int)propertyInfo.Hint)
                .Append(", hintString: \"")
                .Append(propertyInfo.HintString)
                .Append("\", usage: (global::Godot.PropertyUsageFlags)")
                .Append((int)propertyInfo.Usage)
                .Append(", exported: ")
                .Append(propertyInfo.Exported ? "true" : "false");
            if (propertyInfo.ClassName != null)
            {
                source.Append(", className: new global::Godot.StringName(\"")
                    .Append(propertyInfo.ClassName)
                    .Append("\")");
            }
            source.Append(")");
        }

        private static MethodInfo DetermineMethodInfo(GodotMethodData method)
        {
            PropertyInfo returnVal;

            if (method.RetType != null)
            {
                returnVal = DeterminePropertyInfo(method.RetType.Value.MarshalType,
                    method.RetType.Value.TypeSymbol,
                    name: string.Empty);
            }
            else
            {
                returnVal = new PropertyInfo(VariantType.Nil, string.Empty, PropertyHint.None,
                    hintString: null, PropertyUsageFlags.Default, exported: false);
            }

            int paramCount = method.ParamTypes.Length;

            List<PropertyInfo>? arguments;

            if (paramCount > 0)
            {
                arguments = new(capacity: paramCount);

                for (int i = 0; i < paramCount; i++)
                {
                    arguments.Add(DeterminePropertyInfo(method.ParamTypes[i],
                        method.Method.Parameters[i].Type,
                        name: method.Method.Parameters[i].Name));
                }
            }
            else
            {
                arguments = null;
            }

            MethodFlags flags = MethodFlags.Default;

            if (method.Method.IsStatic)
            {
                flags |= MethodFlags.Static;
            }

            return new MethodInfo(method.Method.Name, returnVal, flags, arguments,
                defaultArguments: null);
        }

        private static PropertyInfo DeterminePropertyInfo(MarshalType marshalType, ITypeSymbol typeSymbol, string name)
        {
            var memberVariantType = MarshalUtils.ConvertMarshalTypeToVariantType(marshalType)!.Value;

            var propUsage = PropertyUsageFlags.Default;

            if (memberVariantType == VariantType.Nil)
                propUsage |= PropertyUsageFlags.NilIsVariant;

            string? className = null;
            if (memberVariantType == VariantType.Object && typeSymbol is INamedTypeSymbol namedTypeSymbol)
            {
                className = namedTypeSymbol.GetGodotScriptNativeClassName();
            }

            return new PropertyInfo(memberVariantType, name,
                PropertyHint.None, string.Empty, propUsage, className, exported: false);
        }

        private static void GenerateHasMethodEntry(
            string methodName,
            StringBuilder source
        )
        {
            source.Append("        ");
            source.Append("if (method == MethodName.@");
            source.Append(methodName);
            source.Append(") {\n           return true;\n        }\n");
        }

        private static void GenerateMethodInvoker(
            GodotMethodData method,
            StringBuilder source
        )
        {
            string methodName = method.Method.Name;

            source.Append("        if (method == MethodName.@");
            source.Append(methodName);
            source.Append(" && args.Count == ");
            source.Append(method.ParamTypes.Length);
            source.Append(") {\n");

            if (method.RetType != null)
                source.Append("            var callRet = ");
            else
                source.Append("            ");

            source.Append("@");
            source.Append(methodName);
            source.Append("(");

            for (int i = 0; i < method.ParamTypes.Length; i++)
            {
                if (i != 0)
                    source.Append(", ");

                source.AppendNativeVariantToManagedExpr(string.Concat("args[", i.ToString(), "]"),
                    method.ParamTypeSymbols[i], method.ParamTypes[i]);
            }

            source.Append(");\n");

            if (method.RetType != null)
            {
                source.Append("            ret = ");

                source.AppendManagedToNativeVariantExpr("callRet",
                    method.RetType.Value.TypeSymbol, method.RetType.Value.MarshalType);
                source.Append(";\n");

                source.Append("            return true;\n");
            }
            else
            {
                source.Append("            ret = default;\n");
                source.Append("            return true;\n");
            }

            source.Append("        }\n");
        }
    }
}
