namespace SailwindVirtualCrew
{
    public interface IWindowPosition
    {
        string WindowKey { get; }
        float[] GetPosition();
        float[] GetDefaultPosition();
        /// <summary>Position from the top left; a user height or width of 0 means the window's default.</summary>
        void SetPosition(float x, float y, float userHeight, float userWidth = 0f);
    }
}
