using Microsoft.VisualStudio.TestTools.UnitTesting;
using PersikMusic.Core;

namespace PersikMusic.Tests
{
    [TestClass]
    public class SecurityHelperTests
    {
        [TestMethod]
        public void HashPassword_ProducesPbkdf2Hash()
        {
            string password = "SecretPassword123!";
            string hash = SecurityHelper.HashPassword(password);

            Assert.IsNotNull(hash);
            StringAssert.StartsWith(hash, "PBKDF2$");
        }

        [TestMethod]
        public void VerifyPassword_ValidPassword_ReturnsTrue()
        {
            string password = "HiFiSecurePassword2026!";
            string hash = SecurityHelper.HashPassword(password);

            bool isValid = SecurityHelper.VerifyPassword(password, hash);
            Assert.IsTrue(isValid);
        }

        [TestMethod]
        public void VerifyPassword_InvalidPassword_ReturnsFalse()
        {
            string password = "CorrectPassword";
            string wrongPassword = "WrongPassword";
            string hash = SecurityHelper.HashPassword(password);

            bool isValid = SecurityHelper.VerifyPassword(wrongPassword, hash);
            Assert.IsFalse(isValid);
        }
    }
}
