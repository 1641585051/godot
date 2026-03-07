using System;

namespace Godot
{
    // The ProFiling-related interfaces might need extra properties to control and provide certain functions, and these properties can be defined here.
    namespace ProFiling
    {   
#if USE_TRACY
        /// <summary>
        /// Tracy usually won't analyze generic methods because they generate unnecessary extra generic code. If you want to work with generic methods, you need to add the GenerateMethodUsingTypes attribute to the method.
        /// tip: Each GenerateMethodUsingTypes attribute corresponds to a generated version
        /// </summary>
        [AttributeUsage(AttributeTargets.Method)]
        public class GenerateMethodUsingTypesAttribute : Attribute
        {
            /// <summary>
            /// Array of parameter types of the generation method that needs to be analyzed
            /// </summary>
            public Type[] UsingTypeArr { get; }

            /// <summary>
            /// A list of parameter types, where all non-generic parameters use their own type, and generic parameters are replaced with GenerateMethodUsingTypesAttribute. 
            /// The return type of the method needs to be written at the end of the list.
            /// e.g.([typeof(int),typeof(GenerateMethodUsingTypesAttribute),typeof(string)]) 
            /// </summary>
            public Type[] OtherTypeArr { get; }

            public GenerateMethodUsingTypesAttribute(Type[] usingTypeArr, Type[] otherTypeArr)
            {
                UsingTypeArr = usingTypeArr;
                OtherTypeArr = otherTypeArr;
                
            }
        }


        /// <summary>
        /// If a method uses the OverName attribute, the name of the zone in Tracy will be changed to the name specified in the OverName attribute.
        /// </summary>
        [AttributeUsage(AttributeTargets.Method)]
        public class OverNameAttribute : Attribute
        {
            public string name { get; }

            public OverNameAttribute(string overrideName)
            {
                name = overrideName;
            }
        }

        /// <summary>
        /// If a method uses the OverColor attribute, the color of the zone in Tracy will be changed to the name specified in the OverColorattribute. OverColorAttribute need a parameter that's a string type (e.g:\"Colors.Red\") 
        /// </summary>
        [AttributeUsage(AttributeTargets.Method)]
        public class OverColorAttribute : Attribute
        {
            public string color { get; }

            public OverColorAttribute(string overrideColor)
            {
                color = overrideColor;
            }

        }

        /// <summary>
        /// If a method uses the OverText attribute, the text of the zone in Tracy will be changed to the name specified in the OverTextattribute.
        /// </summary>
        [AttributeUsage(AttributeTargets.Method)]
        public class OverTextAttribute : Attribute
        {
            public string text { get; }

            public OverTextAttribute(string overrideText)
            {
                text = overrideText;
            }

        }

        /// <summary>
        /// Detailed recording is done by analyzing symbols of assemblies not in the current project within the function on the existing tags and marking them together. The marking scope of these symbols is limited to the current function. IsLimitDetectionBeyondTheMethodsScope is meant to solve the problem of releasing detection resources repeatedly. Setting it to true means the detection resources aren't released, but this strategy can cause the detection to end early. The default value is false.
        /// </summary>
        [AttributeUsage(AttributeTargets.Method)]
        public class DetailedRecordAttribute : Attribute
        {
            public bool IsLimitDetectionBeyondTheMethodsScope { get; } 

            public DetailedRecordAttribute(bool isLimitDetectionBeyondTheMethodsScope = false)
            {
                IsLimitDetectionBeyondTheMethodsScope = isLimitDetectionBeyondTheMethodsScope;
            }

        }


#endif

    }
}
