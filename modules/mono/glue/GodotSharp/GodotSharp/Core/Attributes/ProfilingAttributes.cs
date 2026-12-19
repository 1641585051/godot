using System;

namespace Godot
{
    /// The ProFiling-related interfaces might need extra properties to control and provide certain functions, and these properties can be defined here.
    namespace ProFiling
    {   
#if USE_TRACY
        /// <summary>
        /// If a method uses the OverName attribute, the name of the zone in Tracy will be changed to the name specified in the OverName attribute.
        /// </summary>
        [AttributeUsage(AttributeTargets.Method)]
        public class OverNameAttribute : Attribute
        {
            public string name;

            /// <summary>
            /// create a new overName attrrbute instance
            /// </summary>
            /// <param name="overrideName">a new name that's been recorded</param>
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
            public string color;

            /// <summary>
            /// create a new overColor attrrbute instance
            /// </summary>
            /// <param name="overrideColor">a new color name that's been recorded</param>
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
            public string text;

            /// <summary>
            /// create a new overText attrrbute instance
            /// </summary>
            /// <param name="overrideText">a new text name that's been recorded</param>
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
            public bool IsLimitDetectionBeyondTheMethodsScope = false;

            public DetailedRecordAttribute(bool isLimitDetectionBeyondTheMethodsScope)
            {
                IsLimitDetectionBeyondTheMethodsScope = isLimitDetectionBeyondTheMethodsScope;
            }

        }


#endif

    }
}
